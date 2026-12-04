using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace F2.App;

internal sealed record GitDiffPreview(string Path, GitDiffView View, string Text, GitImagePair? Images = null);

public sealed partial class MainWindow
{
    private bool diffOpen;
    private GitDiffPreview? visibleDiff;

    private void CloseDiff(object sender, RoutedEventArgs args) => Browser.DismissGitPreview();

    private async void UpdateGitPreview(GitDiffPreview? preview)
    {
        visibleDiff = preview;
        GitBeforeImage.Source = GitAfterImage.Source = null;
        GitImageDiff.Visibility = Visibility.Collapsed;
        DiffScroll.Visibility = Visibility.Visible;
        if (preview is null)
        {
            if (diffOpen)
            {
                diffOpen = false;
                DiffText.Inlines.Clear();
                UpdateEditorLayout();
            }
            return;
        }

        diffOpen = true;
        DiffPath.Text = preview.Path;
        ToolTipService.SetToolTip(DiffPath, preview.Path);
        DiffScope.Text = preview.View switch
        {
            GitDiffView.Changes => "Working tree diff",
            GitDiffView.Staged => "Staged diff",
            GitDiffView.Outgoing => "Outgoing diff",
            _ => "Incoming diff",
        };

        DiffText.Inlines.Clear();
        const int maxLines = 2500;
        string[] lines = preview.Text.ReplaceLineEndings("\n").Split('\n', maxLines + 1);
        if (lines.Length > maxLines)
        {
            lines[^1] = "[Diff preview truncated]";
        }
        bool inHunk = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            inHunk |= line.StartsWith("@@", StringComparison.Ordinal);
            var run = new Run { Text = line };
            string? colour = !inHunk || line.Length == 0 ? null : line[0] switch
            {
                '+' => "SystemFillColorSuccessBrush",
                '-' => "SystemFillColorCriticalBrush",
                '@' => "TextFillColorSecondaryBrush",
                _ => null,
            };
            if (colour is not null && Application.Current.Resources.TryGetValue(colour, out var resource) && resource is Brush brush)
            {
                run.Foreground = brush;
            }
            DiffText.Inlines.Add(run);
            if (i < lines.Length - 1)
            {
                DiffText.Inlines.Add(new LineBreak());
            }
        }
        UpdateEditorLayout();
        DiffScroll.ChangeView(null, 0, null, disableAnimation: true);

        if (preview.Images is { } pair)
        {
            var before = await DecodeGitImageAsync(pair.Before);
            var after = await DecodeGitImageAsync(pair.After);
            if (!ReferenceEquals(visibleDiff, preview) || (before is null && after is null)) return;
            GitBeforeImage.Source = before;
            GitAfterImage.Source = after;
            GitBeforeMissing.Visibility = before is null ? Visibility.Visible : Visibility.Collapsed;
            GitAfterMissing.Visibility = after is null ? Visibility.Visible : Visibility.Collapsed;
            GitImageDiff.Visibility = Visibility.Visible;
            DiffScroll.Visibility = Visibility.Collapsed;
        }
    }

    private static async Task<BitmapImage?> DecodeGitImageAsync(byte[]? bytes)
    {
        if (bytes is null) return null;
        try
        {
            using var source = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(source))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            source.Seek(0);
            var image = new BitmapImage { DecodePixelWidth = 640 };
            await image.SetSourceAsync(source);
            return image;
        }
        catch (Exception error) when (error is IOException or ArgumentException or
                                     System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return null;
        }
    }
}
