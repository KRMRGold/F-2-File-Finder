using System.Runtime.InteropServices;
using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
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
    private ScrollViewer? previewTextScroll;
    private double previewTextOffset;

    // Media and text share one preview sequence, in folder list order.
    private static bool IsPreviewable(BrowserEntry entry) =>
        !entry.IsFolder && !entry.IsLink && PreviewFiles.IsPreviewable(entry.Name);

    private static bool IsTextPreview(string path) =>
        PreviewFiles.Classify(Path.GetFileName(path)) == PreviewKind.Text;

    internal void InitPreview()
    {
        // handledEventsToo: the read-only text box scrolls itself on wheel and
        // marks the event handled, but wheel over the card must still cycle
        // files exactly as it does over images.
        PreviewCard.AddHandler(PointerWheelChangedEvent,
            new PointerEventHandler(BrowseMediaWithWheel), handledEventsToo: true);
        PreviewText.AddHandler(DoubleTappedEvent,
            new DoubleTappedEventHandler(OpenPreviewTextInEditor), handledEventsToo: true);
        // Remember where the text was scrolled to before a wheel gesture, so
        // the text box's own wheel scrolling can be undone after cycling.
        PreviewText.PointerMoved += (_, _) => CapturePreviewTextOffset();
        PreviewText.KeyUp += (_, _) => CapturePreviewTextOffset();
    }

    private void CapturePreviewTextOffset()
    {
        previewTextScroll ??= FindDescendant<ScrollViewer>(PreviewText);
        if (previewTextScroll is not null)
        {
            previewTextOffset = previewTextScroll.VerticalOffset;
        }
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } nested) return nested;
        }
        return null;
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

    private void OpenPreviewInEditor(object sender, RoutedEventArgs args)
    {
        if (previewPath is { } path) OpenDocument?.Invoke(path);
    }

    private void OpenPreviewTextInEditor(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (stopped || previewPath is not { } path || !IsTextPreview(path)) return;
        args.Handled = true;
        OpenDocument?.Invoke(path);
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
        bool overText = IsWithin(args.OriginalSource, PreviewText);
        if (args.Handled && !overText)
        {
            return;
        }
        string? pathBefore = previewPath;
        double offsetBefore = previewTextOffset;
        BrowseMediaWithWheelCore(args);
        if (overText)
        {
            // The text box already scrolled itself; the wheel means "next
            // file", so put the text back (top for a new file).
            double offset = StringComparer.Ordinal.Equals(pathBefore, previewPath) ? offsetBefore : 0;
            previewTextOffset = offset;
            DispatcherQueue.TryEnqueue(() =>
            {
                previewTextScroll ??= FindDescendant<ScrollViewer>(PreviewText);
                previewTextScroll?.ChangeView(null, offset, null, disableAnimation: true);
            });
        }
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
        PreviewText.Visibility = Visibility.Collapsed;
        PreviewText.Text = "";
        PreviewOpenEditor.Visibility = Visibility.Collapsed;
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
        AutomationProperties.SetName(PreviewText, $"Text preview for {name}");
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
                (string text, bool truncated) = await Task.Run(() => ReadTextPreview(path), work.Token);
                work.Token.ThrowIfCancellationRequested();
                PreviewText.Text = text;
                previewTextOffset = 0;
                PreviewText.Visibility = Visibility.Visible;
                PreviewOpenEditor.Visibility = Visibility.Visible;
                PreviewState.Text = "";
                string format = extension.TrimStart('.').ToUpperInvariant();
                PreviewSize.Text = truncated
                    ? $"{format} · {size} · first {MediaDisplay.FileSize(TextPreview.MaximumBytes)} shown"
                    : $"{format} · {size}";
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
                if (IsTextPreview(path))
                {
                    PreviewOpenEditor.Visibility = Visibility.Visible;
                }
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
