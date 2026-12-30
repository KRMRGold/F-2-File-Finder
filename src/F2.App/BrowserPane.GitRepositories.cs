using System.Text.Json;
using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace F2.App;

public sealed partial class BrowserPane
{
    private static readonly string GitTrustFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "git-repositories");

    private static readonly GitApprovalStore GitApprovals = new(GitTrustFolder);

    private static bool IsGitEnabled(string root) => GitApprovals.Check(root) == GitApproval.Approved;

    private static string? ApprovalNotice(GitApproval approval) => approval switch
    {
        GitApproval.Replaced => "The .git file or folder changed identity. Check the repository before enabling Git again.",
        GitApproval.Invalid => "The saved approval is invalid. Review this repository to replace it.",
        _ => null,
    };

    private static string[] RememberedRepositories()
    {
        try
        {
            var roots = new List<string>();
            foreach (var file in Directory.EnumerateFiles(GitTrustFolder, "*.json"))
            {
                try
                {
                    var saved = JsonSerializer.Deserialize<RememberedGitRepository>(File.ReadAllText(file));
                    if (saved is not null && Path.IsPathFullyQualified(saved.Root))
                    {
                        roots.Add(saved.Root);
                    }
                }
                catch (Exception error) when (IsFileError(error) || error is JsonException) { }
            }
            return roots.ToArray();
        }
        catch (Exception error) when (IsFileError(error))
        {
            return [];
        }
    }

    private async void ChooseGitRepository(object sender, RoutedEventArgs args)
    {
        string[] pins = LoadPins();
        var roots = await Task.Run(() =>
        {
            var candidates = RememberedRepositories().ToList();
            foreach (string pin in pins)
            {
                try
                {
                    if (GitRepository.FindWorkingTreeRoot(LocalPaths.Normalize(pin)) is { } root)
                    {
                        candidates.Add(root);
                    }
                }
                catch (Exception error) when (IsFileError(error)) { }
            }
            return candidates;
        });
        if (stopped || gitWriting || IsTransferring || GitPanel.Visibility != Visibility.Visible)
        {
            return;
        }

        var menu = new MenuFlyout();
        menu.Items.Add(FileCommand("Follow active column", "\uE8B7", "", () => SelectGitRepository(null)));
        menu.Items.Add(FileCommand("Browse for a repository…", "\uE838", "", async () =>
        {
            try
            {
                var folder = await new FolderPicker(OwnerId).PickSingleFolderAsync();
                if (folder is null || stopped) return;
                string? root = await Task.Run(() => GitRepository.FindWorkingTreeRoot(LocalPaths.Normalize(folder.Path)));
                if (root is null)
                {
                    GitFeedback.Text = "This folder is outside a Git repository.";
                    return;
                }
                SelectGitRepository(root);
            }
            catch (Exception error) when (IsFileError(error))
            {
                GitFeedback.Text = error.Message;
            }
        }));
        foreach (string root in roots.Distinct(LocalPaths.Comparer).OrderBy(FolderName))
        {
            var item = FileCommand(FolderName(root), "\uE8B7", "", () => SelectGitRepository(root));
            ToolTipService.SetToolTip(item, root);
            menu.Items.Add(item);
        }
        // Also when approval was replaced/invalid: gitRepository is
        // null then, but the saved approval can still be forgotten.
        if ((gitRepository?.Root ?? pendingGitRoot) is { } current)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(FileCommand("Forget this repository", "\uE711", "", () =>
            {
                try
                {
                    File.Delete(GitApprovals.RecordPath(current));
                    UpdateGitFolder(GitLocation, force: true);
                }
                catch (Exception error) when (IsFileError(error))
                {
                    GitFeedback.Text = error.Message;
                }
            }));
        }
        menu.ShowAt(GitRepositoryMenu);
    }

    private async void RemoveMissingGitRepositories(object sender, RoutedEventArgs args) =>
        await RemoveMissingAsync(overviewRows.Values.Where(row => row.Missing).Select(row => row.Root).ToArray());

    private async Task RemoveMissingAsync(string[] roots)
    {
        if (!CanUseOverview || confirmingOverviewSync || roots.Length == 0) return;
        hiddenOverviewChanging = true;
        UpdateGitOverviewButtons();
        bool refresh = false;
        int removed = 0;
        string? failure = null;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = roots.Length == 1 ? "Remove missing repository?" : "Remove missing repositories?",
                Content = ScrollableGitText("Remove these entries and their Git approvals from F-2? Files, Git history and pinned folders stay untouched. Returning repositories will need approval again.\n\n" +
                    string.Join("\n", roots.Order(LocalPaths.Comparer))),
                PrimaryButtonText = "Remove",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || stopped || gitWriting || IsTransferring) return;
            refresh = true;
            foreach (string root in roots)
            {
                if (stopped) break;
                try
                {
                    bool missing = await Task.Run(() =>
                    {
                        if (GitRepositoryDiscovery.Inspect(root) != GitLocationState.Missing) return false;
                        File.Delete(GitApprovals.RecordPath(root));
                        return true;
                    });
                    if (!missing) continue;
                    overviewRows.Remove(root);
                    if (LocalPaths.Comparer.Equals(selectedGitRoot, root)) selectedGitRoot = null;
                    if (LocalPaths.Comparer.Equals(gitRepository?.Root, root))
                    {
                        gitFolder = null;
                        gitRepository = null;
                        gitStatus = null;
                    }
                    removed++;
                    if (hiddenOverviewRoots.Contains(root))
                        hiddenOverviewRoots = await Task.Run(() => SaveGitRepositoryVisibility(root, false));
                }
                catch (Exception error) when (IsFileError(error) || error is JsonException)
                {
                    failure = error.Message;
                }
            }
        }
        finally
        {
            hiddenOverviewChanging = false;
            if (!stopped) UpdateGitOverviewButtons();
        }
        if (!stopped && refresh)
        {
            UpdateGitPathBadges();
            RenderGitOverview();
            if (removed < roots.Length) await LoadGitOverviewAsync(checkRemotes: false);
            ShowNotice($"Removed {removed} of {roots.Length} missing entries from F-2. {failure}".TrimEnd(),
                actionable: failure is not null);
        }
    }

    private void SelectGitRepository(string? root, bool refresh = true)
    {
        if (gitWriting || IsTransferring) return;
        gitOverviewMode = false;
        GitOverview.Visibility = Visibility.Collapsed;
        GitDetails.Visibility = Visibility.Visible;
        selectedGitRoot = root;
        UpdateGitFolder(GitLocation, force: refresh);
    }
}
