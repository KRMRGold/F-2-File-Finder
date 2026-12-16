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
    private static readonly HashSet<string> imageExtensions =
        new([".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".svg", ".heic", ".avif"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> videoExtensions =
        new([".mp4", ".m4v", ".mov", ".webm", ".mkv", ".avi", ".wmv"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> audioExtensions =
        new([".wav", ".mp3", ".flac", ".aac", ".m4a", ".ogg", ".opus", ".wma", ".aif", ".aiff"],
            StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherQueueTimer previewPlaybackTimer;
    private MediaPlayer? previewPlayer;
    private bool updatingPreviewSeek;
    private StorageFile? previewDragFile;
    private CancellationTokenSource? previewWork;
    private string? previewPath;
    private int previewWheelDelta;

    private static bool IsPreviewable(BrowserEntry entry)
    {
        if (entry.IsFolder || entry.IsLink) return false;
        string extension = Path.GetExtension(entry.Name);
        return imageExtensions.Contains(extension) || videoExtensions.Contains(extension) || audioExtensions.Contains(extension);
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
        BrowserRow? target = null;
        for (int i = current + direction; i >= 0 && i < column.Rows.Count; i += direction)
        {
            BrowserRow row = column.Rows[i];
            if (IsPreviewable(row.Entry) &&
                LocalPaths.Comparer.Equals(Path.GetDirectoryName(row.Entry.Path), parent))
            {
                target = row;
                if (--steps == 0)
                {
                    break;
                }
            }
        }
        if (target is not null)
        {
            SelectOnly(column, target);
            navigation.Focus(target.Entry.Path);
            UpdateImagePreview(active);
            column.List.ScrollIntoView(target);
            ScheduleRender();
        }
    }

    private void StartPreviewMedia(StorageFile file, bool audio)
    {
        string mediaKind = audio ? "Audio" : "Video";
        PreviewSize.Text = $"{mediaKind} · {file.FileType.TrimStart('.').ToUpperInvariant()}";
        AutomationProperties.SetName(PreviewMedia, $"{mediaKind} preview");
        var player = new MediaPlayer { AutoPlay = false };
        previewPlayer = player;
        player.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (previewPlayer != player) return;
            PreviewState.Text = "";
            PreviewPlay.IsEnabled = true;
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
        PreviewState.Text = "Loading preview…";
        PreviewCard.Visibility = Visibility.Visible;
        using var work = new CancellationTokenSource();
        previewWork = work;
        try
        {
            await Task.Run(() => LocalPaths.RequireOrdinaryPath(path), work.Token);
            StorageFile file = await StorageFile.GetFileFromPathAsync(path).AsTask(work.Token);
            work.Token.ThrowIfCancellationRequested();
            previewDragFile = file;
            string extension = Path.GetExtension(path);
            bool audio = audioExtensions.Contains(extension);
            if (audio || videoExtensions.Contains(extension))
            {
                StartPreviewMedia(file, audio);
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
                    PreviewSize.Text = "SVG";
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
                    PreviewSize.Text = $"{decoder.OrientedPixelWidth:N0} × {decoder.OrientedPixelHeight:N0} · GIF";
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
                PreviewSize.Text = $"{decoder.OrientedPixelWidth:N0} × {decoder.OrientedPixelHeight:N0}";
                PreviewState.Text = "";
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsFileError(error) || error is COMException or InvalidOperationException)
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
}
