using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace F2.App;

internal sealed record GitDiffPreview(string Path, GitDiffView View, string Text);

public sealed partial class MainWindow
{
    private bool diffOpen;

    private void CloseDiff(object sender, RoutedEventArgs args) => Browser.DismissGitPreview();

    private void UpdateGitPreview(GitDiffPreview? preview)
    {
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
    }
}
