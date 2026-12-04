using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace F2.App;

public sealed partial class MainWindow
{
    private BufferView? ActiveView => Tabs.SelectedItem is TabViewItem tab ? views.GetValueOrDefault(tab) : null;

    private static string ToEditorText(string text) => text.Replace("\n", "\r\n", StringComparison.Ordinal);

    private static MergeConflicts GetConflicts(BufferView view)
    {
        string text = view.Editor.Text;
        if (!StringComparer.Ordinal.Equals(view.AnalyzedText, text) || view.Conflicts is null)
        {
            view.AnalyzedText = text;
            view.Conflicts = MergeConflicts.Parse(text);
        }
        return view.Conflicts;
    }

    private void UpdateConflictPanel()
    {
        BufferView? view = ActiveView;
        bool visible = view is not null && (view.ConflictRequested || Browser.HasGitConflict(view.Document.Path));
        ConflictPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible || view is null)
        {
            return;
        }

        MergeConflicts conflicts = GetConflicts(view);
        int count = conflicts.Hunks.Count;
        view.ConflictIndex = Math.Clamp(view.ConflictIndex, 0, Math.Max(0, count - 1));
        ConflictSummary.Text = conflicts.Incomplete ? "Some conflict markers need manual editing."
            : count > 0 ? $"Conflict {view.ConflictIndex + 1} of {count}"
            : view.Document.IsDirty ? "Markers cleared. Save and stage your resolution."
            : "Review the file, then stage your resolution.";
        ConflictChoices.Visibility = NextConflictButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ConflictChoices.IsHitTestVisible = !busy;
        KeepCurrentButton.IsEnabled = KeepIncomingButton.IsEnabled = KeepBothButton.IsEnabled = !busy;
        NextConflictButton.IsEnabled = !busy && count > 1;
        StageResolutionButton.Content = view.Document.IsDirty ? "Save and stage" : "Stage resolution";
        StageResolutionButton.IsEnabled = !busy && !Browser.IsTransferring && !conflicts.HasMarkers;
    }

    private static void SelectConflict(BufferView view)
    {
        var blocks = GetConflicts(view).Hunks;
        if (blocks.Count > view.ConflictIndex)
        {
            var block = blocks[view.ConflictIndex];
            view.Editor.Focus(FocusState.Programmatic);
            view.Editor.Select(block.Start, block.Length);
        }
    }

    private void NextConflict(object sender, RoutedEventArgs args)
    {
        if (ActiveView is not { } view)
        {
            return;
        }
        int count = GetConflicts(view).Hunks.Count;
        if (count > 0)
        {
            view.ConflictIndex = (view.ConflictIndex + 1) % count;
            UpdateConflictPanel();
            SelectConflict(view);
        }
    }

    private void KeepCurrent(object sender, RoutedEventArgs args) => ApplyConflict(block => block.Current);
    private void KeepIncoming(object sender, RoutedEventArgs args) => ApplyConflict(block => block.Incoming);
    private void KeepBoth(object sender, RoutedEventArgs args) => ApplyConflict(block => block.Current + block.Incoming);

    private void ApplyConflict(Func<MergeConflictHunk, string> choose)
    {
        if (busy || ActiveView is not { } view)
        {
            return;
        }

        var blocks = GetConflicts(view).Hunks;
        if (view.ConflictIndex >= blocks.Count)
        {
            return;
        }

        var block = blocks[view.ConflictIndex];
        string original = view.Editor.Text;
        string replacement = choose(block);
        view.Editor.Select(block.Start, block.Length);
        if (StringComparer.Ordinal.Equals(view.Editor.SelectedText, original.Substring(block.Start, block.Length)))
        {
            view.Editor.SelectedText = replacement;
        }
        else
        {
            view.Editor.Text = original.Remove(block.Start, block.Length).Insert(block.Start, replacement);
            view.Editor.Select(block.Start, 0);
        }

        UpdateConflictPanel();
        SelectConflict(view);
    }

    private async void StageResolution(object sender, RoutedEventArgs args)
    {
        if (busy || Browser.IsTransferring || ActiveView is not { } view || GetConflicts(view).HasMarkers)
        {
            return;
        }

        busy = true;
        UpdateEditorStatus();
        try
        {
            if (view.Document.IsDirty && !await SaveAsync(view.Document))
            {
                return;
            }

            view.Editor.IsReadOnly = true;
            await Browser.StageEditorResolutionAsync(view.Document.Path, view.Document.Text);
            view.ConflictRequested = false;
            editorMessage = "Staged resolution.";
        }
        catch (Exception error) when (BrowserPane.IsFileError(error) || error is InvalidDataException)
        {
            editorMessage = $"Could not stage resolution. {error.Message}";
        }
        finally
        {
            view.Editor.IsReadOnly = false;
            busy = false;
            UpdateEditorStatus();
        }
    }
}
