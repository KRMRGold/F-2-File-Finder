using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace F2.App;

public sealed partial class BrowserPane
{
    private void ResizeGitPanel(object sender, DragDeltaEventArgs args)
    {
        FrameworkElement panel = gitOverviewMode ? GitOverviewList : GitFileArea;
        if (panel.Visibility == Visibility.Visible)
        {
            panel.Height = ResizePanelHeight(panel, args.VerticalChange, 75);
        }
    }

    // Bottom dock minimum: header + sliver of media + control rows
    // (158 with media rows shown, less for image/text/PDF).
    private void ResizePreviewPanel(object sender, DragDeltaEventArgs args) =>
        PreviewCard.Height = ResizePanelHeight(PreviewCard, args.VerticalChange,
            PreviewCard.MinHeight > 0 ? PreviewCard.MinHeight : 110);

    private double ResizePanelHeight(FrameworkElement panel, double change, double minimum) =>
        Math.Clamp(panel.Height - change, minimum, Math.Max(minimum, panel.ActualHeight + ColumnScroll.ActualHeight - 90));

    private static string CommitCount(int count) => $"{count:N0} {(count == 1 ? "commit" : "commits")}";

    private async Task<bool> ConfirmGitSyncAsync(GitStatus reviewed, string label, string summary)
    {
        var repository = gitRepository;
        if (repository is null || gitRead is not null || GitLocation is null) return false;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = label,
            Content = new TextBlock { Text = $"{FolderName(repository.Root)} · {reviewed.Branch}\n\n{summary}",
                TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = label,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary && repository == gitRepository &&
            reviewed == gitStatus && gitRead is null;
    }

    private void ShowGitSyncMenu(object sender, RoutedEventArgs args)
    {
        if (gitStatus is not { } status) return;
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        if (status.IsRebasing)
        {
            menu.Items.Add(FileCommand("Abort rebase", "\uE711", "", async () =>
            {
                if (HasUnsavedDocuments?.Invoke() == true)
                {
                    GitFeedback.Text = "Save open edits before aborting the rebase.";
                    return;
                }
                if (await ConfirmGitSyncAsync(status, "Abort rebase",
                    "Return to the state before the rebase and discard the in-progress conflict resolutions."))
                {
                    await RunGitAction("Rebase aborted.", (repository, _) => repository.AbortRebaseAsync());
                }
            }));
        }
        else
        {
            bool diverged = status.Ahead > 0 && status.Behind > 0;
            bool canPull = !status.IsMerging && status.Behind > 0 && status.Files.Count == 0;
            bool canPush = !status.IsMerging && status.Ahead > 0 && status.Behind == 0 &&
                           status.Files.All(file => !file.Conflict);
            menu.Items.Add(FileCommand("Fetch", "\uE72C", "", async () => await FetchGitAsync()));
            menu.Items.Add(FileCommand(diverged ? "Merge incoming" : "Pull", "\uE896", "",
                async () => await PullGitAsync(), canPull));
            menu.Items.Add(FileCommand("Push", "\uE898", "", async () => await PushGitAsync(), canPush));
            bool canRebase = canPull && status.UpstreamTip is not null;
            menu.Items.Add(FileCommand("Pull with rebase", "\uE72C", "", async () =>
            {
                if (HasUnsavedDocuments?.Invoke() == true)
                {
                    GitFeedback.Text = "Save open edits before rebasing.";
                    return;
                }
                if (await ConfirmGitSyncAsync(status, "Pull with rebase",
                    $"Replay {CommitCount(status.Ahead)} from {status.Branch} on top of {CommitCount(status.Behind)} already fetched from {status.Upstream}."))
                {
                    await RunGitAction("", (repository, _) => repository.RebaseIncomingAsync(status));
                }
            }, canRebase));
        }
        menu.ShowAt(GitSyncMenu);
    }
}
