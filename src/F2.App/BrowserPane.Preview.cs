using System.Runtime.InteropServices;
using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace F2.App;

public sealed partial class BrowserPane
{
    private static readonly string AutoplaySetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "autoplay.enabled");
    private static readonly string LoopSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "loop.enabled");

    private static readonly string VolumeSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "volume.txt");
    private bool previewVolumeChanged;

    private readonly DispatcherQueueTimer previewPlaybackTimer;
    private MediaPlayer? previewPlayer;
    private bool updatingPreviewSeek;
    private StorageFile? previewDragFile;
    private CancellationTokenSource? previewWork;
    private string? previewPath;
    private int previewWheelDelta;

    // The text page is the inline editor. Dirty buffers are kept per path so
    // wheeling or selecting away and back restores unsaved text; clean
    // documents are dropped and reloaded from disk on the next visit.
    private readonly Dictionary<string, TextDocument> inlineBuffers = new(LocalPaths.Comparer);
    private TextDocument? inlineDocument;
    private bool inlineReadOnly;
    private bool inlineSaving;
    private bool settingInlineText;
    private string? inlineNote;

    /// <summary>Set by MainWindow: is this file open in an editor tab?</summary>
    internal Func<string, bool>? IsOpenInEditorTab { get; set; }

    internal bool HasDirtyInlineBuffers => inlineBuffers.Values.Any(buffer => buffer.IsDirty);

    internal IReadOnlyList<TextDocument> DirtyInlineBuffers =>
        inlineBuffers.Values.Where(buffer => buffer.IsDirty).ToArray();

    internal bool HasDirtyInlineBuffer(string path) =>
        inlineBuffers.TryGetValue(path, out TextDocument? buffer) && buffer.IsDirty;

    internal bool HasDirtyInlineBufferIn(string[] sources) => inlineBuffers.Values.Any(buffer =>
        buffer.IsDirty && sources.Any(source => LocalPaths.Chain(source, buffer.Path).Count > 0));

    internal bool InlinePageFocused =>
        inlineDocument is not null && PreviewText.FocusState != FocusState.Unfocused;

    internal void DiscardInlineBuffer(TextDocument document)
    {
        inlineBuffers.Remove(document.Path);
        if (inlineDocument == document)
        {
            // Reload from disk so the discarded text cannot be saved back.
            inlineDocument = null;
            inlineNote = null;
            if (previewPath is { } path && LocalPaths.Comparer.Equals(path, document.Path))
            {
                LoadImagePreview(path);
            }
            else
            {
                UpdateInlineStatus();
            }
        }
    }

    /// <summary>Reload the text page (e.g. after an editor tab opens/closes
    /// for the shown file, which changes whether the page may edit it).</summary>
    internal void RefreshTextPreview(string? onlyPath = null)
    {
        if (previewPath is { } path && IsTextPreview(path) &&
            (onlyPath is null || LocalPaths.Comparer.Equals(path, onlyPath)))
        {
            LoadImagePreview(path);
        }
    }

    // Media and text share one preview sequence, in folder list order.
    private static bool IsPreviewable(BrowserEntry entry) =>
        !entry.IsFolder && !entry.IsLink && PreviewFiles.IsPreviewable(entry.Name);

    private static bool IsTextPreview(string path) =>
        PreviewFiles.Classify(Path.GetFileName(path)) == PreviewKind.Text;

    internal void InitPreview()
    {
        // handledEventsToo so the card sees wheel events even when a child
        // (volume slider, text box) marked them handled; BrowseMediaWithWheel
        // decides: over the text it scrolls the text, anywhere else on the
        // card (black sides, details) it cycles files like media.
        PreviewCard.AddHandler(PointerWheelChangedEvent,
            new PointerEventHandler(BrowseMediaWithWheel), handledEventsToo: true);
        PreviewText.TextChanged += PreviewTextChanged;
    }

    private void PreviewTextChanged(object sender, TextChangedEventArgs args)
    {
        if (settingInlineText || inlineDocument is not { } document ||
            !LocalPaths.Comparer.Equals(document.Path, previewPath))
        {
            return;
        }
        document.Edit(PreviewText.Text);
        if (document.IsDirty)
        {
            inlineBuffers[document.Path] = document;
        }
        else
        {
            inlineBuffers.Remove(document.Path);
        }
        inlineNote = null;
        UpdateInlineStatus();
    }

    private void UpdateInlineStatus()
    {
        bool dirty = inlineDocument?.IsDirty == true;
        PreviewSave.Visibility = inlineDocument is not null ? Visibility.Visible : Visibility.Collapsed;
        PreviewSave.IsEnabled = dirty && !inlineSaving;
        PreviewStatus.Text = inlineNote ?? (dirty ? "Unsaved changes" : "");
        if (previewPath is { } path && IsTextPreview(path))
        {
            PreviewName.Text = dirty ? $"{Path.GetFileName(path)} \u2022" : Path.GetFileName(path);
        }
    }

    private async void SavePreviewClicked(object sender, RoutedEventArgs args) =>
        await SaveInlinePageAsync();

    internal async Task<bool> SaveInlinePageAsync() =>
        inlineDocument is { } document && await SaveInlineBufferAsync(document);

    internal async Task<bool> SaveInlineBufferAsync(TextDocument document)
    {
        if (!document.IsDirty)
        {
            return true;
        }
        if (inlineSaving)
        {
            return false;
        }
        inlineSaving = true;
        bool shown = inlineDocument == document;
        if (shown)
        {
            PreviewText.IsReadOnly = true;
            inlineNote = "Saving\u2026";
            UpdateInlineStatus();
        }
        try
        {
            await Task.Run(document.SaveAsync);
            if (!document.IsDirty)
            {
                inlineBuffers.Remove(document.Path);
            }
            if (shown)
            {
                inlineNote = $"Saved {document.Name}";
            }
            RefreshAfterFileChange();
            return true;
        }
        catch (Exception error) when (IsFileError(error) || error is InvalidDataException)
        {
            // Keep the dirty buffer; never lose text silently.
            if (shown)
            {
                inlineNote = $"Could not save: {error.Message}";
            }
            ShowNotice($"Could not save {document.Name}. {error.Message}", actionable: true);
            return false;
        }
        finally
        {
            inlineSaving = false;
            if (shown && inlineDocument == document)
            {
                PreviewText.IsReadOnly = inlineReadOnly;
            }
            UpdateInlineStatus();
        }
    }

    private void UpdateImagePreview(ColumnNavigation? active)
    {
        string? path = null;
        if (active is not null && navigation.FocusedItem is { } selected && navigation.Selected.Contains(selected) &&
            panes[active].Rows.Any(row => LocalPaths.Comparer.Equals(row.Entry.Path, selected) && IsPreviewable(row.Entry)))
        {
            path = selected;
        }

        if (!StringComparer.Ordinal.Equals(previewPath, path))
        {
            previewPath = path;
            LoadImagePreview(path);
        }
    }

    private async void OpenPreviewDefault(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (stopped || previewDragFile is not { Path: var path })
        {
            return;
        }

        args.Handled = true;
        await OpenDefaultAsync(path);
    }

    private async void OpenPreviewWith(object sender, RoutedEventArgs args)
    {
        if (previewPath is { } path) await LaunchAsync(path, ShowAppPicker);
    }

    private void PreviewContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (previewPath is not { } path) return;
        var menu = new MenuFlyout();
        if (IsTextPreview(path))
        {
            menu.Items.Add(FileCommand("Open in editor", "\uE70F", "", () => OpenDocument?.Invoke(path)));
        }
        menu.Items.Add(FileCommand("Open with…", "\uE8E5", "", async () => await LaunchAsync(path, ShowAppPicker)));
        menu.Items.Add(FileCommand("Open in default app", "\uE8A7", "", async () => await OpenDefaultAsync(path)));
        if (args.TryGetPosition(PreviewCard, out var point))
        {
            menu.ShowAt(PreviewCard, point);
        }
        else
        {
            menu.ShowAt(PreviewCard);
        }
        args.Handled = true;
    }

    private void BrowseMediaWithWheel(object sender, PointerRoutedEventArgs args)
    {
        // Wheel over the text page scrolls the text itself, exactly like
        // the editor. Wheel anywhere else on the card (the black sides of
        // the frame, the details) cycles files, unless another control
        // (the volume slider) already used it.
        if (args.Handled || IsWithin(args.OriginalSource, PreviewText))
        {
            return;
        }
        BrowseMediaWithWheelCore(args);
    }

    private void BrowseMediaWithWheelCore(PointerRoutedEventArgs args)
    {
        var wheel = args.GetCurrentPoint(PreviewCard).Properties;
        if (wheel.IsHorizontalMouseWheel || wheel.MouseWheelDelta == 0 || IsTransferring ||
            previewPath is not { } path || navigation.Active is not { } active || HasRequest(active) ||
            !LocalPaths.Comparer.Equals(navigation.FocusedItem, path) || !navigation.Selected.Contains(path))
        {
            return;
        }

        args.Handled = true;
        const int wheelNotch = 120;
        previewWheelDelta += wheel.MouseWheelDelta;
        int steps = Math.Abs(previewWheelDelta / wheelNotch);
        int direction = -Math.Sign(previewWheelDelta);
        previewWheelDelta %= wheelNotch;
        if (steps == 0)
        {
            return;
        }

        FolderColumn column = panes[active];
        int current = 0;
        while (current < column.Rows.Count && !LocalPaths.Comparer.Equals(column.Rows[current].Entry.Path, path))
        {
            current++;
        }
        if (current == column.Rows.Count)
        {
            return;
        }

        string? parent = Path.GetDirectoryName(path);
        // One mixed sequence: images, video, audio and text in list order.
        // Entries that must be skipped get a blank name, which never classifies.
        string[] names = column.Rows.Select(row =>
            IsPreviewable(row.Entry) &&
            LocalPaths.Comparer.Equals(Path.GetDirectoryName(row.Entry.Path), parent)
                ? row.Entry.Name : "").ToArray();
        int targetIndex = PreviewFiles.Step(names, current, direction, steps);
        BrowserRow? target = targetIndex >= 0 ? column.Rows[targetIndex] : null;
        if (target is not null)
        {
            SelectOnly(column, target);
            navigation.Focus(target.Entry.Path);
            UpdateImagePreview(active);
            column.List.ScrollIntoView(target);
            ScheduleRender();
        }
    }

    private void StartPreviewMedia(StorageFile file, bool audio, string size)
    {
        string mediaKind = audio ? "Audio" : "Video";
        PreviewSize.Text = $"{mediaKind} · {file.FileType.TrimStart('.').ToUpperInvariant()} · {size}";
        AutomationProperties.SetName(PreviewMedia, $"{mediaKind} preview");
        var player = new MediaPlayer
        {
            AutoPlay = false,
            IsLoopingEnabled = PreviewLoop.IsChecked == true,
            Volume = PreviewVolume.Value / 100
        };
        previewPlayer = player;
        player.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (previewPlayer != player) return;
            PreviewState.Text = "";
            PreviewPlay.IsEnabled = true;
            if (PreviewAutoplay.IsChecked == true) player.Play();
            UpdatePreviewPlayback();
        });
        player.PlaybackSession.PlaybackStateChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (previewPlayer != player) return;
            UpdatePreviewPlayback();
            if (player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
            {
                previewPlaybackTimer.Start();
            }
            else
            {
                previewPlaybackTimer.Stop();
            }
        });
        player.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (previewPlayer != player) return;
            StopPreviewMedia();
            PreviewState.Text = $"{mediaKind} preview unavailable";
        });
        try
        {
            PreviewMedia.SetMediaPlayer(player);
            PreviewMedia.Visibility = Visibility.Visible;
            PreviewCard.MinHeight = 138;
            PreviewDetailsColumn.Width = new GridLength(302);
            PreviewTime.Text = MediaDisplay.PlaybackTime(TimeSpan.Zero, TimeSpan.Zero);
            PreviewPlaybackControls.Visibility = Visibility.Visible;
            player.Source = MediaSource.CreateFromStorageFile(file);
        }
        catch
        {
            StopPreviewMedia();
            throw;
        }
    }

    private void StopPreviewMedia()
    {
        PreviewMedia.Visibility = PreviewPlaybackControls.Visibility = Visibility.Collapsed;
        PreviewCard.MinHeight = 0;
        PreviewDetailsColumn.Width = new GridLength(1, GridUnitType.Star);
        if (previewVolumeChanged)
        {
            SavePlaybackSetting(VolumeSetting, "volume", true, ((int)PreviewVolume.Value).ToString());
            previewVolumeChanged = false;
        }
        previewPlaybackTimer.Stop();
        PreviewPlay.Content = "Play";
        PreviewPlay.IsEnabled = PreviewSeek.IsEnabled = false;
        if (previewPlayer is not { } player) return;
        previewPlayer = null;
        PreviewMedia.SetMediaPlayer(null);
        var source = player.Source as MediaSource;
        player.Dispose();
        source?.Dispose();
    }

    private void TogglePreviewAutoplay(object sender, RoutedEventArgs args)
    {
        bool enabled = PreviewAutoplay.IsChecked == true;
        if (enabled && PreviewPlay.IsEnabled) previewPlayer?.Play();
        SavePlaybackSetting(AutoplaySetting, "Autoplay", enabled);
    }

    private void TogglePreviewLoop(object sender, RoutedEventArgs args)
    {
        bool enabled = PreviewLoop.IsChecked == true;
        if (previewPlayer is { } player) player.IsLoopingEnabled = enabled;
        SavePlaybackSetting(LoopSetting, "Loop", enabled);
    }

    private void LoadPreviewVolume()
    {
        try
        {
            if (File.Exists(VolumeSetting) && int.TryParse(File.ReadAllText(VolumeSetting), out int volume))
                PreviewVolume.Value = Math.Clamp(volume, 0, 100);
        }
        catch (Exception error) when (IsFileError(error))
        {
            // Keep the default volume when the preference is unavailable.
        }
    }

    private void ChangePreviewVolume(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (previewPlayer is not { } player) return;
        player.Volume = args.NewValue / 100;
        previewVolumeChanged = true;
    }

    private void SavePlaybackSetting(string path, string name, bool enabled, string value = "")
    {
        try
        {
            if (enabled)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, value);
            }
            else File.Delete(path);
        }
        catch (Exception error) when (IsFileError(error))
        {
            ShowNotice($"Could not remember {name}. The change applies to this session only.");
        }
    }

    private void TogglePreviewPlayback(object sender, RoutedEventArgs args)
    {
        if (previewPlayer is not { } player) return;
        if (player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) player.Pause();
        else player.Play();
    }

    private void UpdatePreviewPlayback()
    {
        if (previewPlayer is not { } player) return;
        var session = player.PlaybackSession;
        PreviewPlay.Content = session.PlaybackState == MediaPlaybackState.Playing ? "Pause" : "Play";
        PreviewTime.Text = MediaDisplay.PlaybackTime(session.Position, session.NaturalDuration);
        double duration = session.NaturalDuration.TotalSeconds;
        updatingPreviewSeek = true;
        try
        {
            PreviewSeek.IsEnabled = session.CanSeek && duration > 0;
            PreviewSeek.Maximum = Math.Max(0.1, duration);
            PreviewSeek.Value = Math.Clamp(session.Position.TotalSeconds, 0, PreviewSeek.Maximum);
        }
        finally
        {
            updatingPreviewSeek = false;
        }
    }

    private void SeekPreview(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (!updatingPreviewSeek && PreviewSeek.IsEnabled && previewPlayer is { } player)
        {
            player.PlaybackSession.Position = TimeSpan.FromSeconds(args.NewValue);
        }
    }

    private void ResetPreviewWheel(object sender, PointerRoutedEventArgs args) => previewWheelDelta = 0;

    private void HideImagePreview(object sender, RoutedEventArgs args)
    {
        if (inlineDocument is { IsDirty: true } document)
        {
            ShowNotice($"Unsaved changes to {document.Name} are kept. Select the file again to save them.");
        }
        LoadImagePreview(null);
    }

    private async void LoadImagePreview(string? path)
    {
        previewWork?.Cancel();
        previewWork = null;
        if (PreviewImage.Source is BitmapImage { IsPlaying: true } previousAnimation) previousAnimation.Stop();
        PreviewImage.Source = null;
        previewDragFile = null;
        StopPreviewMedia();
        // Detach the shown document first so clearing the page cannot edit
        // the previous file's buffer; a dirty buffer stays in inlineBuffers.
        inlineDocument = null;
        inlineReadOnly = false;
        inlineNote = null;
        PreviewTextFrame.Visibility = Visibility.Collapsed;
        settingInlineText = true;
        try { PreviewText.Text = ""; }
        finally { settingInlineText = false; }
        PreviewSave.Visibility = Visibility.Collapsed;
        PreviewStatus.Text = "";
        PreviewSize.Text = "";
        if (path is null)
        {
            previewWheelDelta = 0;
            PreviewCard.Visibility = Visibility.Collapsed;
            return;
        }

        string name = Path.GetFileName(path);
        PreviewName.Text = name;
        ToolTipService.SetToolTip(PreviewName, name);
        AutomationProperties.SetName(PreviewImage, $"Image preview for {name}");
        AutomationProperties.SetName(PreviewText, $"Edit {name}");
        PreviewState.Text = "Loading preview…";
        PreviewCard.Visibility = Visibility.Visible;
        using var work = new CancellationTokenSource();
        previewWork = work;
        try
        {
            long bytes = await Task.Run(() =>
            {
                LocalPaths.RequireOrdinaryPath(path);
                return new FileInfo(path).Length;
            }, work.Token);
            work.Token.ThrowIfCancellationRequested();
            string size = MediaDisplay.FileSize(bytes);
            PreviewSize.Text = size;
            ToolTipService.SetToolTip(PreviewSize, $"{bytes:N0} bytes");
            StorageFile file = await StorageFile.GetFileFromPathAsync(path).AsTask(work.Token);
            work.Token.ThrowIfCancellationRequested();
            previewDragFile = file;
            string extension = Path.GetExtension(path);
            bool audio = MarkdownMedia.AudioExtensions.Contains(extension);
            if (audio || MarkdownMedia.VideoExtensions.Contains(extension))
            {
                StartPreviewMedia(file, audio, size);
                return;
            }
            if (IsTextPreview(path))
            {
                await LoadTextPreviewAsync(path, size, extension, work.Token);
                return;
            }

            using var stream = await file.OpenAsync(FileAccessMode.Read).AsTask(work.Token);
            if (extension.Equals(".svg", StringComparison.OrdinalIgnoreCase))
            {
                var svg = new SvgImageSource();
                var status = await svg.SetSourceAsync(stream).AsTask(work.Token);
                if (!work.IsCancellationRequested)
                {
                    PreviewImage.Source = status == SvgImageSourceLoadStatus.Success ? svg : null;
                    PreviewState.Text = PreviewImage.Source is null ? "SVG preview unavailable" : "";
                    PreviewSize.Text = $"SVG · {size}";
                }
                return;
            }
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream).AsTask(work.Token);
            const double maximumDimension = 1000;
            double scale = Math.Min(1.0, maximumDimension / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            if (extension.Equals(".gif", StringComparison.OrdinalIgnoreCase) && decoder.FrameCount > 1)
            {
                stream.Seek(0);
                var animation = new BitmapImage
                {
                    AutoPlay = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled,
                    DecodePixelWidth = (int)Math.Max(1, Math.Round(decoder.PixelWidth * scale)),
                };
                await animation.SetSourceAsync(stream).AsTask(work.Token);
                if (!work.IsCancellationRequested)
                {
                    PreviewImage.Source = animation;
                    PreviewSize.Text = $"{decoder.OrientedPixelWidth:N0} × {decoder.OrientedPixelHeight:N0} · GIF · {size}";
                    PreviewState.Text = "";
                }
                return;
            }

            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale)),
                ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale)),
            };
            using SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied, transform, ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb).AsTask(work.Token);
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap).AsTask(work.Token);
            if (!work.IsCancellationRequested)
            {
                PreviewImage.Source = source;
                PreviewSize.Text = $"{decoder.OrientedPixelWidth:N0} × {decoder.OrientedPixelHeight:N0} · {size}";
                PreviewState.Text = "";
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsFileError(error) || error is COMException or InvalidOperationException or InvalidDataException)
        {
            if (!work.IsCancellationRequested)
            {
                PreviewState.Text = "Preview unavailable";
            }
        }
        finally
        {
            if (previewWork == work)
            {
                previewWork = null;
            }
        }
    }

    private async Task LoadTextPreviewAsync(string path, string size, string extension,
        CancellationToken token)
    {
        string format = extension.Length > 1
            ? extension.TrimStart('.').ToUpperInvariant() : "Text";
        PreviewSize.Text = $"{format} · {size}";
        bool openInTab = IsOpenInEditorTab?.Invoke(path) == true;

        if (inlineBuffers.TryGetValue(path, out TextDocument? dirty) && dirty.IsDirty)
        {
            // Unsaved inline edits win over whatever is on disk. If the file
            // also got opened in an editor tab, the page goes read-only so
            // the two buffers cannot diverge; Save still writes this buffer.
            inlineDocument = dirty;
            inlineNote = openInTab
                ? "Open in editor tab — page is read-only; unsaved inline edits are kept."
                : inlineSaving ? "Saving…" : null;
            SetPreviewText(ToInlineText(dirty.Text), readOnly: openInTab || inlineSaving, path);
            return;
        }
        inlineBuffers.Remove(path);

        if (openInTab)
        {
            inlineNote = "Open in editor tab — edit there.";
            await ShowReadOnlyTextAsync(path, size, format, token);
            return;
        }

        try
        {
            TextDocument document = await Task.Run(() => TextDocument.OpenAsync(path), token);
            token.ThrowIfCancellationRequested();
            inlineDocument = document;
            inlineNote = null;
            SetPreviewText(ToInlineText(document.Text), readOnly: false, path);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (IsFileError(error) || error is InvalidDataException)
        {
            // Binary, over 1 MiB, mixed line endings, unreadable: show the
            // truncated read-only preview instead of editing.
            inlineNote = $"Read-only here: {error.Message}";
            await ShowReadOnlyTextAsync(path, size, format, token);
        }
    }

    private async Task ShowReadOnlyTextAsync(string path, string size, string format,
        CancellationToken token)
    {
        try
        {
            (string text, bool truncated) = await Task.Run(() => ReadTextPreview(path), token);
            token.ThrowIfCancellationRequested();
            if (truncated)
            {
                PreviewSize.Text =
                    $"{format} · {size} · first {MediaDisplay.FileSize(TextPreview.MaximumBytes)} shown";
            }
            SetPreviewText(text, readOnly: true, path);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (IsFileError(error) || error is InvalidDataException)
        {
            PreviewState.Text = "Preview unavailable";
            PreviewStatus.Text = inlineNote ?? "";
        }
    }

    private void SetPreviewText(string text, bool readOnly, string path)
    {
        inlineReadOnly = readOnly;
        PreviewText.IsReadOnly = readOnly;
        settingInlineText = true;
        try { PreviewText.Text = text; }
        finally { settingInlineText = false; }
        PreviewTextFrame.Visibility = Visibility.Visible;
        PreviewState.Text = "";
        AutomationProperties.SetName(PreviewText,
            readOnly ? $"Read-only preview of {Path.GetFileName(path)}" : $"Edit {Path.GetFileName(path)}");
        UpdateInlineStatus();
    }

    private static string ToInlineText(string text) =>
        text.Replace("\n", "\r\n", StringComparison.Ordinal);

    private static (string Text, bool Truncated) ReadTextPreview(string path)
    {
        LocalPaths.RequireOrdinaryPath(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete, bufferSize: 4096, FileOptions.SequentialScan);
        bool truncated = file.Length > TextPreview.MaximumBytes;
        byte[] bytes = new byte[(int)Math.Min(file.Length, TextPreview.MaximumBytes)];
        file.ReadExactly(bytes);
        return (TextPreview.Decode(bytes, truncated), truncated);
    }
}
