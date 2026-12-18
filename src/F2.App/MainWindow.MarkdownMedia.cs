using System.Net.Http;
using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

namespace F2.App;

public sealed partial class MainWindow
{
    private MarkdownPlayer? playingMarkdown;

    private void StopMarkdownMedia()
    {
        playingMarkdown?.Reset();
        playingMarkdown = null;
    }

    private sealed class MarkdownPlayer
    {
        private static readonly HttpClient client = new(new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false,
        }) { MaxResponseContentBufferSize = 48 * 1024 * 1024, Timeout = TimeSpan.FromSeconds(45) };

        private readonly MainWindow owner;
        private readonly MarkdownMedia media;
        private readonly Button load = new() { FontSize = 12, Padding = new Thickness(9, 4, 9, 4) };
        private readonly TextBlock status = MarkdownText();
        private readonly Border surface = new() { MaxHeight = 460 };
        private readonly StackPanel panel = new() { Spacing = 4 };
        private CancellationTokenSource? request;
        private MediaPlayer? player;
        private FrameworkElement? controls;
        private IRandomAccessStream? stream;

        public MarkdownPlayer(MainWindow owner, MarkdownMedia media, string label)
        {
            this.owner = owner;
            this.media = media;
            string action = media.Remote is { } remote ? $"Load from {remote.IdnHost}" : $"Play {media.Kind.ToString().ToLowerInvariant()}";
            load.Content = new TextBlock { Text = action, TextWrapping = TextWrapping.Wrap };
            ToolTipService.SetToolTip(load, media.Location);
            status.FontSize = 12;
            if (media.Kind != MediaKind.Image || media.Remote != null)
            {
                var title = MarkdownText(label);
                title.FontSize = 13;
                title.MaxLines = 2;
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                panel.Children.Add(title);
            }
            panel.Children.Add(surface);
            panel.Children.Add(load);
            panel.Children.Add(status);
            load.Click += async (_, _) => await LoadAsync();
            panel.Loaded += async (_, _) =>
            {
                if (media.Remote is null && media.Kind == MediaKind.Image && request is null)
                    await LoadAsync();
            };
            panel.Unloaded += (_, _) => Reset();
            Reset();
        }

        public FrameworkElement View => panel;

        public void Reset()
        {
            request?.Cancel();
            request?.Dispose();
            request = null;
            if (controls != null) panel.Children.Remove(controls);
            controls = null;
            if (surface.Child is MediaPlayerElement video) video.SetMediaPlayer(null);
            if (surface.Child is Image { Source: BitmapImage { IsPlaying: true } image }) image.Stop();
            surface.Child = null;
            var source = player?.Source as MediaSource;
            player?.Dispose();
            player = null;
            source?.Dispose();
            stream?.Dispose();
            stream = null;
            if (owner.playingMarkdown == this) owner.playingMarkdown = null;
            load.IsEnabled = true;
            load.Visibility = media.Kind == MediaKind.Image && media.Remote is null ? Visibility.Collapsed : Visibility.Visible;
            status.Visibility = Visibility.Collapsed;
        }

        private void Fail(string reason)
        {
            Reset();
            status.Text = reason;
            status.Visibility = Visibility.Visible;
            load.Visibility = Visibility.Visible;
            if (media.Remote is null) load.Content = "Retry";
        }

        private FrameworkElement PlaybackControls(MediaPlayer current)
        {
            var bar = new Grid { ColumnSpacing = 6 };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var clock = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(clock, 2);
            bar.Children.Add(clock);
            var toggle = new Button { Content = "Play", FontSize = 12, MinHeight = 0, Height = 27,
                Padding = new Thickness(7, 0, 7, 0), Width = 54 };
            var seek = new Slider { StepFrequency = 0.1, IsThumbToolTipEnabled = false, MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(seek, "Markdown playback position");
            Grid.SetColumn(seek, 1);
            bar.Children.Add(toggle);
            bar.Children.Add(seek);
            bool updating = false;
            var session = current.PlaybackSession;
            void Update()
            {
                if (current != player) return;
                toggle.Content = session.PlaybackState == MediaPlaybackState.Playing ? "Pause" : "Play";
                updating = true;
                try
                {
                    clock.Text = MediaDisplay.PlaybackTime(session.Position, session.NaturalDuration);
                    double duration = session.NaturalDuration.TotalSeconds;
                    seek.IsEnabled = session.CanSeek && duration > 0;
                    seek.Maximum = Math.Max(0.1, duration);
                    seek.Value = Math.Clamp(session.Position.TotalSeconds, 0, seek.Maximum);
                }
                finally { updating = false; }
            }
            toggle.Click += (_, _) =>
            {
                if (current != player) return;
                if (session.PlaybackState == MediaPlaybackState.Playing) current.Pause();
                else current.Play();
            };
            seek.ValueChanged += (_, args) =>
            {
                if (current == player && !updating && seek.IsEnabled)
                    session.Position = TimeSpan.FromSeconds(args.NewValue);
            };
            var queue = panel.DispatcherQueue;
            session.PlaybackStateChanged += (_, _) => queue.TryEnqueue(() => Update());
            session.PositionChanged += (_, _) => queue.TryEnqueue(() => Update());
            current.MediaOpened += (_, _) => queue.TryEnqueue(() => Update());
            Update();
            return bar;
        }

        private async Task LoadAsync()
        {
            if (request != null || !panel.IsLoaded) return;
            if (media.Kind != MediaKind.Image)
            {
                owner.StopMarkdownMedia();
                owner.playingMarkdown = this;
            }
            request = new CancellationTokenSource();
            var token = request.Token;
            load.IsEnabled = false;
            status.Text = "Loading…";
            status.Visibility = Visibility.Visible;
            try
            {
                string? mime = null;
                StorageFile? file = null;
                if (media.Remote is { } uri)
                {
                    var download = await DownloadAsync(uri, token);
                    token.ThrowIfCancellationRequested();
                    mime = download.Type;
                    stream = new MemoryStream(download.Bytes, writable: false).AsRandomAccessStream();
                }
                else
                {
                    await Task.Run(() => LocalPaths.RequireOrdinaryPath(media.Location), token);
                    file = await StorageFile.GetFileFromPathAsync(media.Location).AsTask(token);
                    token.ThrowIfCancellationRequested();
                }

                if (media.Kind == MediaKind.Image || mime?.StartsWith("image/") == true)
                {
                    if (file != null)
                    {
                        var opened = await file.OpenAsync(FileAccessMode.Read).AsTask(token);
                        if (token.IsCancellationRequested) { opened.Dispose(); return; }
                        stream = opened;
                    }
                    var image = new Image { Stretch = Stretch.Uniform, MaxHeight = 460 };
                    AutomationProperties.SetName(image, Path.GetFileName(media.Location));
                    if (media.Extension == ".svg" || mime == "image/svg+xml")
                    {
                        var svg = new SvgImageSource();
                        var result = await svg.SetSourceAsync(stream!).AsTask(token);
                        if (result != SvgImageSourceLoadStatus.Success) throw new IOException();
                        image.Source = svg;
                    }
                    else
                    {
                        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream!).AsTask(token);
                        token.ThrowIfCancellationRequested();
                        stream!.Seek(0);
                        double scale = Math.Min(1, 1000.0 / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
                        var bitmap = new BitmapImage
                        {
                            DecodePixelWidth = Math.Max(1, (int)(decoder.PixelWidth * scale)),
                            AutoPlay = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled,
                        };
                        await bitmap.SetSourceAsync(stream!).AsTask(token);
                        image.Source = bitmap;
                    }
                    token.ThrowIfCancellationRequested();
                    surface.Child = image;
                    stream?.Dispose();
                    stream = null;
                }
                else
                {
                    var audio = media.Kind == MediaKind.Audio || mime?.StartsWith("audio/") == true;
                    var video = new MediaPlayerElement { AutoPlay = false, AreTransportControlsEnabled = false, IsHitTestVisible = false,
                        Stretch = Stretch.Uniform, Height = audio ? 0 : 170 };
                    if (!audio) video.SizeChanged += (_, e) =>
                    {
                        double height = Math.Clamp(e.NewSize.Width * 9 / 16, 124, 460);
                        if (Math.Abs(video.Height - height) > 1) video.Height = height;
                    };
                    var current = player = new MediaPlayer { AutoPlay = false };
                    var queue = panel.DispatcherQueue;
                    current.MediaFailed += (_, _) => queue.TryEnqueue(() =>
                    {
                        if (current == player) Fail("Playback unavailable. Check the file and Windows codecs.");
                    });
                    video.SetMediaPlayer(current);
                    surface.Child = video;
                    current.Source = file is not null ? MediaSource.CreateFromStorageFile(file)
                        : MediaSource.CreateFromStream(stream!, mime is null or "application/octet-stream" ? "video/mp4" : mime);
                    controls = PlaybackControls(current);
                    panel.Children.Add(controls);
                    // A local Play click starts playback. Remote Load is consent to fetch only.
                    if (file != null) current.Play();
                }
                status.Visibility = load.Visibility = Visibility.Collapsed;
            }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                    Fail(error is HttpRequestException { StatusCode: { } code } ? $"Media unavailable (HTTP {(int)code})." :
                        media.Remote != null ? "Could not load this media. Check access, format and the 48 MB limit." :
                        $"Cannot preview {Path.GetFileName(media.Location)}.");
            }
        }

        private static async Task<(byte[] Bytes, string? Type)> DownloadAsync(Uri original, CancellationToken token)
        {
            Uri url = original;
            for (int hop = 0; hop <= 3; hop++)
            {
                using var response = await client.GetAsync(url, token).ConfigureAwait(false);
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    url = new Uri(url, location);
                    if (!MarkdownMedia.AcceptRedirect(original, url)) throw new HttpRequestException();
                    continue;
                }
                response.EnsureSuccessStatusCode();
                string? type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
                if (type is "text/html" or "application/xhtml+xml") throw new HttpRequestException();
                return (await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false), type);
            }
            throw new HttpRequestException();
        }
    }
}
