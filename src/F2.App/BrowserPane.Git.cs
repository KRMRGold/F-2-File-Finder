using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace F2.App;

public sealed partial class BrowserPane
{
    private GitRepository? gitRepository;
    private string? selectedGitRoot;
    private string? GitLocation => selectedGitRoot ?? navigation.Active?.Path;
    private string? pendingGitRoot;
    private GitStatus? gitStatus;
    private CancellationTokenSource? gitRead;
    private CancellationTokenSource? gitDiffRead;
    private string? gitFolder;
    private GitPathStatus gitPaths = new();
    private bool gitWriting;
    private bool updatingGitFiles;
    private readonly HashSet<string> collapsedGitGroups = new(StringComparer.Ordinal);
    internal Func<bool>? HasUnsavedDocuments { get; set; }
    internal event Action<string>? OpenConflictDocument;
    internal event Action? GitStatusChanged;
    internal event Action<GitDiffPreview?>? GitPreviewChanged;

    internal bool HasGitConflict(string path) => gitPaths.Get(path, isFolder: false).HasFlag(GitPathState.Conflict);

    private void ToggleGit(object sender, RoutedEventArgs args) =>
        SetGitPanelVisible(GitToggle.IsChecked == true);

    private void CloseGitPanel(object sender, RoutedEventArgs args)
    {
        if (gitWriting || IsTransferring) return;
        GitToggle.IsChecked = false;
        SetGitPanelVisible(false);
        GitToggle.Focus(FocusState.Programmatic);
    }

    private void SetGitPanelVisible(bool visible)
    {
        GitPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
        {
            if (GitFileView.SelectedItem is null)
            {
                GitFileView.SelectedItem = GitChangesView;
            }
            if (gitOverviewMode)
            {
                ShowRepositoryOverview();
            }
            else
            {
                UpdateGitFolder(GitLocation);
            }
        }
        else
        {
            gitRead?.Cancel();
            DismissGitPreview();
        }
    }

    private async void RefreshGit(object sender, RoutedEventArgs args)
    {
        if (GitRefresh.IsEnabled && GitLocation is { } folder)
        {
            await LoadGitAsync(folder, manualRefresh: true);
        }
    }

    internal void RefreshAfterFileChange() => ScheduleRender(immediate: true);

    private void UpdateGitFolder(string? folder, bool force = false)
    {
        folder = selectedGitRoot ?? folder;
        if (stopped || gitWriting || IsTransferring || gitOverviewMode || GitPanel.Visibility != Visibility.Visible || folder is null)
        {
            return;
        }

        if (force || gitRead?.IsCancellationRequested == true || !LocalPaths.Comparer.Equals(gitFolder, folder))
        {
            _ = LoadGitAsync(folder, reuseRepositoryStatus: !force);
        }
    }

    private async Task LoadGitAsync(string folder, string? notice = null, bool reuseRepositoryStatus = false,
        bool manualRefresh = false)
    {
        GitBrowserState? current = reuseRepositoryStatus && gitRepository is { } priorRepository && gitStatus is { } priorStatus
            ? new GitBrowserState(priorRepository.Root, priorRepository, priorStatus, null, null) : null;
        gitFolder = folder;
        gitRead?.Cancel();
        using var read = new CancellationTokenSource();
        gitRead = read;
        UpdateGitButtons();
        if (manualRefresh || (notice is null && gitStatus is null))
        {
            GitFeedback.Text = manualRefresh ? "Refreshing local Git status…" : "Reading local status…";
        }

        try
        {
            GitBrowserState result = await Task.Run(() => ReadGitRepositoryAsync(folder, read.Token, current), read.Token);
            if (read.IsCancellationRequested)
            {
                return;
            }
            if (!LocalPaths.Comparer.Equals(gitRepository?.Root, result.Repository?.Root))
            {
                GitMessage.Text = "";
                DismissGitPreview();
            }
            pendingGitRoot = result.PendingRoot;
            gitRepository = result.Repository;
            gitStatus = result.Status;
            if (result.Root is { } root)
            {
                overviewRows[root] = MakeOverviewRow(root, result.Status, result.Error);
            }
            GitFeedback.Text = string.Join(" ", new[] { notice, result.Error }.OfType<string>());
            if (GitFeedback.Text.Length == 0)
            {
                GitFeedback.Text = gitStatus switch
                {
                    { } status when status.Files.Any(file => file.Conflict) =>
                        "Open a conflicted file with Resolve, then save and stage your resolution.",
                    { IsRebasing: true } => "Review the staged resolution, then continue the rebase.",
                    { IsMerging: true } => "Conflicts cleared. Review staged files and commit the merge.",
                    { Ahead: > 0, Behind: > 0, Files.Count: 0 } => "Review Incoming, then merge or rebase.",
                    { Ahead: > 0, Behind: > 0 } => "Commit or stash working changes before merging incoming commits.",
                    _ => "",
                };
            }
            if (manualRefresh && result.Error is null)
            {
                GitFeedback.Text = $"Local Git status refreshed at {DateTime.Now:t}. {GitFeedback.Text}".TrimEnd();
            }
            ShowGitStatus();
            UpdateGitPathBadges();
            ScheduleRender(immediate: true);
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested)
        {
        }
        finally
        {
            if (gitRead == read)
            {
                gitRead = null;
                if (read.IsCancellationRequested)
                {
                    gitFolder = null;
                }
                UpdateGitButtons();
            }
        }
    }

    private static async Task<GitBrowserState> ReadGitRepositoryAsync(string folder, CancellationToken token, GitBrowserState? current = null)
    {
        string? root = null;
        try
        {
            token.ThrowIfCancellationRequested();
            root = GitRepository.FindWorkingTreeRoot(folder);
            if (root is null) return new GitBrowserState(null, null, null, null, null);
            var approval = GitApprovals.Check(root);
            if (approval != GitApproval.Approved)
                return new GitBrowserState(root, null, null, ApprovalNotice(approval), root);
            if (current is not null && LocalPaths.Comparer.Equals(current.Root, root)) return current;

            var repository = await OpenEnabledGitAsync(root, token).ConfigureAwait(false);
            GitStatus status = await repository.StatusAsync(token).ConfigureAwait(false);
            return new GitBrowserState(root, repository, status, null, null);
        }
        catch (Exception error) when (IsFileError(error))
        {
            return new GitBrowserState(root, null, null, error.Message, null);
        }
    }

    private static async Task<GitRepository> OpenEnabledGitAsync(string root, CancellationToken token = default)
    {
        GitRepository? repository = await GitRepository.FindAsync(root, token).ConfigureAwait(false);
        if (repository is null || !LocalPaths.Comparer.Equals(repository.Root, root))
        {
            throw new IOException("Git reported a working tree outside the selected repository.");
        }
        return repository;
    }

    private async void EnableGit(object sender, RoutedEventArgs args)
    {
        if (pendingGitRoot is not { } root || gitRead is not null || IsTransferring)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Enable Git for this repository?",
            Content = new TextBlock
            {
                Text = $"{root}\n\nGit can run programs configured by the repository. Enable it only for folders you trust. F-2 will remember this choice for this repository.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Enable Git",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !stopped)
        {
            try
            {
                await Task.Run(() => GitApprovals.Remember(root));
                // Returning to the overview can cancel the status read below.
                // Never leave the previous Set up row cached after approval.
                overviewRows[root] = MakeOverviewRow(root, null, "Approved · refresh status");
                pendingGitRoot = null;
                GitEnable.Visibility = Visibility.Collapsed;
                UpdateGitFolder(GitLocation, force: true);
            }
            catch (Exception error) when (IsFileError(error))
            {
                GitFeedback.Text = $"Could not remember repository. {error.Message}";
            }
        }
    }

    private sealed record GitBrowserState(string? Root, GitRepository? Repository, GitStatus? Status,
        string? Error, string? PendingRoot);

    private void ShowGitStatus()
    {
        bool found = gitRepository is not null && gitStatus is not null;
        GitEnable.Visibility = pendingGitRoot is null ? Visibility.Collapsed : Visibility.Visible;
        GitFileControls.Visibility = GitFileArea.Visibility = GitCommitRow.Visibility =
            found ? Visibility.Visible : Visibility.Collapsed;
        if (gitRepository is { } repository && gitStatus is { } status)
        {
            GitBranch.Text = $"{FolderName(repository.Root)} · {(status.Detached ? "Detached HEAD" : status.Branch)} ▾";
            ToolTipService.SetToolTip(GitBranch, repository.Root);
            GitTracking.Text = status.IsRebasing ? "Rebase in progress" : status.IsMerging ? "Merge in progress" : status.Upstream is null ? "No tracked branch"
                : $"{status.Upstream}  ·  {status.Behind:N0} incoming  ·  {status.Ahead:N0} outgoing";
            ToolTipService.SetToolTip(GitTracking, GitTracking.Text);
            GitChangesView.Text = $"Changes ({status.Files.Count(file => file.IsChanged):N0})";
            GitStagedView.Text = $"Staged ({status.Files.Count(file => file.IsStaged):N0})";
            GitIncomingView.Text = $"Incoming ({status.Behind:N0})";
            GitOutgoingView.Text = $"Outgoing ({status.Ahead:N0})";
        }
        else
        {
            GitBranch.Text = pendingGitRoot is { } pending ? FolderName(pending) + " ▾" : "Choose repository ▾";
            GitTracking.Text = pendingGitRoot is not null ? $"Git is off for {FolderName(pendingGitRoot)}"
                : GitFeedback.Text.Length == 0 ? "This folder is outside a Git repository" : "";
        }
        ShowGitFiles();
    }

    private void ShowGitFiles()
    {
        var selected = GitFiles.SelectedItem as GitDisplayFile;
        GitDisplayFile[] rows = [];
        if (gitStatus is { } status)
        {
            rows = GitFileView.SelectedItem switch
            {
                var item when item == GitStagedView => status.Files.Where(file => file.IsStaged).Select(file => Describe(file, GitDiffView.Staged)).ToArray(),
                var item when item == GitOutgoingView => status.Outgoing.Select(path => new GitDisplayFile(path, "Outgoing", GitDiffView.Outgoing)).ToArray(),
                var item when item == GitIncomingView => status.Incoming.Select(path => new GitDisplayFile(path, "Incoming", GitDiffView.Incoming)).ToArray(),
                _ => BuildGitOverview(status),
            };
        }
        updatingGitFiles = true;
        try
        {
            GitFiles.ItemsSource = rows;
            GitFiles.SelectedItem = rows.FirstOrDefault(row => row.Group is null && selected is not null &&
                row.Path == selected.Path && row.View == selected.View);
        }
        finally
        {
            updatingGitFiles = false;
        }
        GitNoFiles.Text = rows.Length == 0 ? GitFileView.SelectedItem switch
        {
            var item when item == GitStagedView => "Nothing staged",
            var item when item == GitOutgoingView => "No outgoing files",
            var item when item == GitIncomingView => "No incoming files",
            _ => "No working tree changes",
        } : "";
        UpdateGitButtons();
        _ = ShowGitPreviewAsync();
    }

    private GitDisplayFile[] BuildGitOverview(GitStatus status)
    {
        var rows = new List<GitDisplayFile>();
        AddGroup("Conflicts", status.Files.Where(file => file.Conflict), GitDiffView.Changes);
        AddGroup("Staged", status.Files.Where(file => file.IsStaged), GitDiffView.Staged);
        AddGroup("Unstaged", status.Files.Where(file => file.IsChanged && !file.Conflict), GitDiffView.Changes);
        return rows.ToArray();

        void AddGroup(string label, IEnumerable<GitChange> files, GitDiffView view)
        {
            var entries = files.Select(file => Describe(file, view)).ToArray();
            if (entries.Length == 0 && label == "Conflicts") return;
            bool collapsed = collapsedGitGroups.Contains(label);
            rows.Add(new("", $"{(collapsed ? "▸" : "▾")}  {label} ({entries.Length})", view, Group: label));
            if (!collapsed) rows.AddRange(entries);
        }
    }

    private void ToggleGitGroup(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: GitDisplayFile { Group: { } group } })
        {
            if (!collapsedGitGroups.Add(group)) collapsedGitGroups.Remove(group);
            ShowGitFiles();
        }
    }

    private static GitDisplayFile Describe(GitChange file, GitDiffView view) =>
        new(file.Path, file.Conflict ? "Conflict" : (view == GitDiffView.Staged ? file.Index : file.Worktree) switch
        {
            'A' => "Added",
            'D' => "Deleted",
            'T' => "Type changed",
            '?' => "Untracked",
            _ => "Modified",
        }, view, file.Conflict, file.Index == '?');

    private void UpdateGitButtons()
    {
        if (GitCommit is null || updatingGitFiles)
        {
            return;
        }
        bool ready = gitRead is null && !gitWriting && !IsTransferring;
        GitRefresh.IsEnabled = ready;
        GitRefresh.Content = gitRead is null ? "Refresh" : "Refreshing…";
        GitDetailsClose.IsEnabled = !gitWriting && !IsTransferring;
        GitEnable.IsEnabled = ready;
        GitRepositoryMenu.IsEnabled = !gitWriting && !IsTransferring;
        GitFileView.IsEnabled = ready;
        bool canSync = ready && gitStatus is { Detached: false, Upstream: not null };
        GitSyncMenu.IsEnabled = ready && (canSync || gitStatus?.IsRebasing == true);
        GitSyncMenu.Visibility = gitStatus is null ? Visibility.Collapsed : Visibility.Visible;
        int staged = gitStatus?.Files.Count(file => file.IsStaged) ?? 0;
        GitCommit.Content = gitStatus?.IsRebasing == true ? "Continue rebase" :
            gitStatus?.IsMerging == true ? "Commit merge" :
            $"Commit {staged:N0} staged {(staged == 1 ? "file" : "files")}";
        GitMessage.IsEnabled = gitStatus?.IsRebasing != true;
        GitCommit.IsEnabled = ready && gitStatus is { } status && (status.IsRebasing
            ? status.Files.All(file => !file.IsChanged)
            : !status.Detached && (status.IsMerging || staged > 0) && status.Files.All(file => !file.Conflict) &&
                !string.IsNullOrWhiteSpace(GitMessage.Text));
        GitFiles.IsEnabled = ready;
        bool changesView = GitFileView.SelectedItem == GitChangesView;
        int unstaged = gitStatus?.Files.Count(file => file.IsChanged && !file.Conflict) ?? 0;
        GitStageAllButton.Content = unstaged == 0 ? "Stage all" : $"Stage all ({unstaged:N0})";
        GitStageAllButton.Visibility = changesView ? Visibility.Visible : Visibility.Collapsed;
        GitStageAllButton.IsEnabled = changesView && ready && gitStatus is { IsRebasing: false } current &&
            current.Files.Any(file => file.IsChanged) && current.Files.All(file => !file.Conflict);
    }

    private void GitViewChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (GitFiles is not null && !updatingGitFiles)
        {
            ShowGitFiles();
        }
    }

    private void GitSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!updatingGitFiles)
        {
            UpdateGitButtons();
            _ = ShowGitPreviewAsync();
        }
    }

    internal void DismissGitPreview()
    {
        gitDiffRead?.Cancel();
        GitFiles.SelectedItem = null;
        GitPreviewChanged?.Invoke(null);
    }

    private async Task ShowGitPreviewAsync()
    {
        gitDiffRead?.Cancel();
        if (stopped || GitPanel.Visibility != Visibility.Visible || gitRepository is not { } repository ||
            GitFiles.SelectedItem is not GitDisplayFile { Conflict: false, Group: null } file ||
            !LocalPaths.Comparer.Equals(gitFolder, GitLocation))
        {
            GitPreviewChanged?.Invoke(null);
            return;
        }

        var view = file.View;
        using var read = new CancellationTokenSource();
        gitDiffRead = read;
        GitPreviewChanged?.Invoke(new(file.Path, view, "Loading diff…"));
        try
        {
            string patch = await Task.Run(() => repository.DiffAsync(file.Path, view, file.Untracked, read.Token), read.Token);
            GitImagePair? images = null;
            if (MarkdownMedia.ImageExtensions.Contains(Path.GetExtension(file.Path)))
            {
                try
                {
                    images = await Task.Run(() => repository.ImageDiffAsync(file.Path, view, read.Token), read.Token);
                }
                catch (Exception error) when (IsFileError(error)) { }
            }
            if (!read.IsCancellationRequested)
            {
                GitPreviewChanged?.Invoke(new(file.Path, view,
                    patch.Length > 0 ? patch : "No differences to show.", images));
            }
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsFileError(error))
        {
            if (!read.IsCancellationRequested)
            {
                GitPreviewChanged?.Invoke(new(file.Path, view, error.Message));
            }
        }
        finally
        {
            if (gitDiffRead == read)
            {
                gitDiffRead = null;
            }
        }
    }
    private void GitMessageChanged(object sender, TextChangedEventArgs args) => UpdateGitButtons();

    private async void ChangeGitStage(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: GitDisplayFile { Group: null } file } &&
            GitFiles.Items.Contains(file))
        {
            if (file.Conflict)
            {
                GitFiles.SelectedItem = file;
                OpenSelectedConflict();
                return;
            }
            bool unstage = file.View == GitDiffView.Staged;
            await RunGitAction(unstage ? "Unstaged file." : "Staged file.",
                (repository, status) => unstage ? repository.UnstageAsync(file.Path, status.HasHead) : repository.StageAsync(file.Path));
        }
    }

    private void GitFilesDoubleTapped(object sender, DoubleTappedRoutedEventArgs args) => OpenSelectedConflict();

    private void GitFilesContextRequested(object sender, ContextRequestedEventArgs args)
    {
        if (IsTransferring || gitWriting || gitRead is not null)
        {
            return;
        }
        for (var source = args.OriginalSource as DependencyObject; source is not null; source = VisualTreeHelper.GetParent(source))
        {
            if (source is not ListViewItem { Content: GitDisplayFile { Conflict: true } file } item)
            {
                continue;
            }
            GitFiles.SelectedItem = file;
            var menu = new MenuFlyout();
            menu.Items.Add(FileCommand("Resolve in editor", "\uE70F", "", OpenSelectedConflict));
            menu.Items.Add(FileCommand("Stage working resolution", "\uE73E", "", async () =>
            {
                if (HasUnsavedDocuments?.Invoke() == true)
                {
                    GitFeedback.Text = "Save open edits before staging a working resolution.";
                    return;
                }
                await RunGitAction("Staged resolution.", (repository, _) =>
                    repository.StageResolutionAsync(Path.Combine(repository.Root, file.Path)));
            }));
            args.Handled = true;
            menu.ShowAt(item);
            return;
        }
    }

    private void OpenSelectedConflict()
    {
        if (IsTransferring || gitWriting || gitRead is not null || gitRepository is not { } repository ||
            GitFiles.SelectedItem is not GitDisplayFile { Conflict: true } file)
        {
            return;
        }

        string path = Path.Combine(repository.Root, file.Path);
        if (!File.Exists(path))
        {
            GitFeedback.Text = "This conflict has no working file. Right-click to stage the deletion, or restore the file first.";
            return;
        }
        OpenConflictDocument?.Invoke(path);
    }

    internal async Task StageEditorResolutionAsync(string path, string savedText)
    {
        if (IsTransferring || gitWriting || navigationRequests.Count > 0)
        {
            throw new IOException("Wait for the current operation to finish before staging.");
        }

        gitWriting = true;
        IsTransferring = true;
        UpdateGitButtons();
        Render();
        try
        {
            string? root = await Task.Run(() => GitRepository.FindWorkingTreeRoot(Path.GetDirectoryName(path)!));
            if (root is null || !IsGitEnabled(root))
            {
                throw new IOException("Enable Git for this file’s repository before staging.");
            }
            GitRepository repository = await OpenEnabledGitAsync(root);
            await repository.StageResolutionAsync(path, savedText);
        }
        finally
        {
            gitWriting = false;
            IsTransferring = false;
            RefreshAfterFileChange();
            UpdateGitFolder(GitLocation, force: true);
        }
    }

    private async void StageAllGit(object sender, RoutedEventArgs args) =>
        await RunGitAction("Staged all changes.", (repository, _) => repository.StageAllAsync());

    private async void CommitGit(object sender, RoutedEventArgs args)
    {
        if (gitStatus?.IsRebasing == true)
        {
            if (HasUnsavedDocuments?.Invoke() == true)
            {
                GitFeedback.Text = "Save open edits before continuing the rebase.";
                return;
            }
            await RunGitAction("", (repository, _) => repository.ContinueRebaseAsync());
            return;
        }
        string message = GitMessage.Text.Trim();
        if (message.Length > 0)
        {
            await RunGitAction("Committed staged changes.", async (repository, previous) =>
            {
                GitStatus latest = await repository.StatusAsync();
                static IEnumerable<(string Path, char Index, string? Version)> StagedFiles(GitStatus status) =>
                    status.Files.Where(file => file.IsStaged).Select(file => (file.Path, file.Index, file.IndexVersion));

                if (latest.Branch != previous.Branch || latest.Head != previous.Head || latest.IsMerging != previous.IsMerging ||
                    latest.Files.Any(file => file.Conflict) || !StagedFiles(latest).SequenceEqual(StagedFiles(previous)))
                {
                    throw new IOException("The staged changes changed outside F-2. Review them and try again.");
                }
                await repository.CommitAsync(message);
                GitMessage.Text = "";
            });
        }
    }

    private async Task FetchGitAsync()
    {
        if (gitStatus is { } reviewed && await ConfirmGitSyncAsync(reviewed, "Fetch",
            $"Check {reviewed.Upstream} for new commits. Your branch and working files stay as they are."))
        {
            await RunGitAction("Fetched the tracked remote.", (repository, status) => repository.FetchAsync(status.Branch));
        }
    }

    private async Task PullGitAsync()
    {
        if (HasUnsavedDocuments?.Invoke() == true)
        {
            GitFeedback.Text = "Save open edits before pulling or merging.";
            return;
        }
        if (gitStatus is not { } reviewed) return;
        bool merge = reviewed is { Ahead: > 0, Behind: > 0 };
        string summary = merge ? $"Merge {CommitCount(reviewed.Behind)} from {reviewed.Upstream} into {reviewed.Branch}."
            : $"Fetch and fast-forward {reviewed.Branch} from {reviewed.Upstream}. {CommitCount(reviewed.Behind)} incoming at last fetch.";
        if (!await ConfirmGitSyncAsync(reviewed, merge ? "Merge incoming" : "Pull", summary)) return;
        await RunGitAction(merge ? "" : "Pulled commits.", async (repository, previous) =>
        {
            if (merge)
            {
                await repository.MergeIncomingAsync(previous);
            }
            else
            {
                GitStatus latest = await repository.StatusAsync();
                if (latest.Branch != previous.Branch || latest.Head != previous.Head || latest.Upstream != previous.Upstream)
                {
                    throw new IOException("The current branch changed. Review the incoming files before pulling again.");
                }
                await repository.PullAsync(latest);
            }
            foreach (string path in listings.Keys.Where(path => ContainsPath(repository.Root, path)).ToArray())
            {
                InvalidateListing(path);
            }
        });
    }

    private async Task PushGitAsync()
    {
        if (gitStatus is { } reviewed && await ConfirmGitSyncAsync(reviewed, "Push",
            $"Push {CommitCount(reviewed.Ahead)} from {reviewed.Branch} to {reviewed.Upstream}."))
        {
            await RunGitAction("Pushed commits.", (repository, status) => repository.PushAsync(status));
        }
    }

    private async Task RunGitAction(string success, Func<GitRepository, GitStatus, Task> action)
    {
        if (gitRepository is not { } repository || gitStatus is not { } status ||
            gitFolder is not { } folder || gitRead is not null || gitWriting || IsTransferring ||
            navigationRequests.Count > 0 || IsEditorBusy?.Invoke() == true ||
            !LocalPaths.Comparer.Equals(GitLocation, folder))
        {
            return;
        }

        gitWriting = true;
        IsTransferring = true;
        GitFeedback.Text = "Running Git…";
        UpdateGitButtons();
        Render();
        string message = success;
        try
        {
            if (!await Task.Run(() => IsGitEnabled(repository.Root)))
            {
                throw new IOException("Enable Git again before using this repository.");
            }
            await action(repository, status);
        }
        catch (Exception error) when (IsFileError(error))
        {
            message = error.Message;
        }
        finally
        {
            await LoadGitAsync(folder, message);
            gitWriting = false;
            IsTransferring = false;
            UpdateGitButtons();
            Render();
        }
    }

    private bool IsGitInput(object source)
    {
        for (var current = source as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, GitPanel))
            {
                return true;
            }
        }
        return false;
    }

    private sealed record GitDisplayFile(string Path, string State, GitDiffView View, bool Conflict = false,
        bool Untracked = false, string? Group = null)
    {
        public Visibility GroupVisibility => Group is null ? Visibility.Collapsed : Visibility.Visible;
        public Visibility RowVisibility => Group is null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ActionVisibility => Group is null && View is GitDiffView.Changes or GitDiffView.Staged
            ? Visibility.Visible : Visibility.Collapsed;
        public string Action => Conflict ? "Resolve" : View == GitDiffView.Staged ? "Unstage" : "Stage";
        public override string ToString() => Group is null ? Path : State;
    }
}
