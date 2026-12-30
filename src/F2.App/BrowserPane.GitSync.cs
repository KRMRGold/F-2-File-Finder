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

    /// <summary>Right-click Git submenu for a folder inside a
    /// repository. Omitted outside a repo. An unapproved repo only
    /// gets "Open Git panel here", which lands on the Enable Git
    /// flow; Fetch/Pull/Push never run unapproved, and reuse the
    /// panel's reviewed-status confirmations.</summary>
    private void AddGitFolderCommands(MenuFlyout menu, string folder)
    {
        string? root;
        bool approved;
        try
        {
            root = GitRepository.FindWorkingTreeRoot(folder);
            approved = root is not null && IsGitEnabled(root);
        }
        catch (Exception error) when (IsFileError(error))
        {
            return;
        }
        if (root is null)
        {
            return;
        }
        var git = new MenuFlyoutSubItem { Text = "Git" };
        git.Items.Add(FileCommand("Open Git panel here", "\uE8A7", "",
            () => OpenGitPanelForFolder(root)));
        git.Items.Add(new MenuFlyoutSeparator());
        git.Items.Add(FileCommand("Fetch", "\uE72C", "",
            async () => await GitFolderSyncAsync(root, "fetch"), approved));
        git.Items.Add(FileCommand("Pull", "\uE896", "",
            async () => await GitFolderSyncAsync(root, "pull"), approved));
        git.Items.Add(FileCommand("Push", "\uE898", "",
            async () => await GitFolderSyncAsync(root, "push"), approved));
        menu.Items.Add(git);
    }

    private void OpenGitPanelForFolder(string root)
    {
        if (stopped || gitWriting || IsTransferring)
        {
            return;
        }
        SelectGitRepository(root, refresh: false);
        GitToggle.IsChecked = true;
        SetGitPanelVisible(true);
    }

    private async Task GitFolderSyncAsync(string root, string action)
    {
        if (stopped || gitWriting || IsTransferring)
        {
            return;
        }
        // Load this repository's reviewed status first; the confirm
        // dialogs and RunGitAction guards then apply exactly as they
        // do from the panel. Approval is re-checked by RunGitAction.
        OpenGitPanelForFolder(root);
        await LoadGitAsync(root);
        if (stopped || gitRepository is not { } repository ||
            !LocalPaths.Comparer.Equals(repository.Root, root) ||
            gitStatus is not { } status)
        {
            GitFeedback.Text = "Git is off for this repository. Enable it in the panel first.";
            return;
        }
        switch (action)
        {
            case "fetch" when status.Upstream is null:
                GitFeedback.Text = "This branch has no tracked upstream to fetch.";
                break;
            case "fetch":
                await FetchGitAsync();
                break;
            case "pull" when status.IsMerging || status.IsRebasing:
                GitFeedback.Text = "Finish the merge or rebase in the Git panel first.";
                break;
            case "pull" when status.Behind == 0:
                GitFeedback.Text = "Nothing to pull at the last fetch. Fetch first to check.";
                break;
            case "pull" when status.Files.Count > 0:
                GitFeedback.Text = "Commit or stash working changes before pulling.";
                break;
            case "pull":
                await PullGitAsync();
                break;
            case "push" when status.IsMerging || status.IsRebasing:
                GitFeedback.Text = "Finish the merge or rebase in the Git panel first.";
                break;
            case "push" when status.Ahead == 0:
                GitFeedback.Text = "Nothing to push.";
                break;
            case "push" when status.Behind > 0:
                GitFeedback.Text = "Pull the incoming commits before pushing.";
                break;
            case "push":
                await PushGitAsync();
                break;
        }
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
