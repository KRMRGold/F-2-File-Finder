using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace F2.App;

public sealed partial class BrowserPane
{
    private GitRepository? gitRepository;
    private readonly HashSet<string> enabledGitRoots = new(LocalPaths.Comparer);
    private string? pendingGitRoot;
    private GitStatus? gitStatus;
    private CancellationTokenSource? gitRead;
    private CancellationTokenSource? gitDiffRead;
    private string? gitFolder;
    private HashSet<string> gitColumns = new(LocalPaths.Comparer);
    private GitPathStatus gitPaths = new();
    private bool gitStale;
    private bool gitWriting;
    private bool updatingGitFiles;
    internal Func<bool>? HasUnsavedDocuments { get; set; }
    internal event Action<string>? OpenConflictDocument;
    internal event Action? GitStatusChanged;
    internal event Action<GitDiffPreview?>? GitPreviewChanged;

    internal bool HasGitConflict(string path) => gitPaths.Get(path, isFolder: false).HasFlag(GitPathState.Conflict);

    private void ToggleGit(object sender, RoutedEventArgs args)
    {
        bool visible = GitToggle.IsChecked == true;
        GitPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
        {
            if (GitFileView.SelectedIndex < 0)
            {
                GitFileView.SelectedIndex = 0;
            }
            UpdateGitFolder(navigation.Active?.Path, force: true);
        }
        else
        {
            DismissGitPreview();
        }
    }

    private void RefreshGit(object sender, RoutedEventArgs args) => UpdateGitFolder(navigation.Active?.Path, force: true);

    internal void MarkGitChanged()
    {
        gitStale = true;
        ScheduleRender(immediate: true);
    }

    private void UpdateGitFolder(string? folder, bool force = false)
    {
        if (stopped || gitWriting || IsTransferring || folder is null)
        {
            return;
        }

        var columns = navigation.Columns.Select(column => column.Path).ToHashSet(LocalPaths.Comparer);
        if (force || gitStale || !LocalPaths.Comparer.Equals(gitFolder, folder) || !gitColumns.SetEquals(columns))
        {
            gitStale = false;
            _ = LoadGitAsync(folder, columns);
        }
    }

    private async Task LoadGitAsync(string folder, HashSet<string> columns, string? notice = null)
    {
        gitFolder = folder;
        gitColumns = columns;
        gitRead?.Cancel();
        using var read = new CancellationTokenSource();
        gitRead = read;
        UpdateGitButtons();
        if (notice is null)
        {
            GitFeedback.Text = "Checking Git status…";
        }

        try
        {
            var enabled = enabledGitRoots.ToHashSet(LocalPaths.Comparer);
            GitBrowserState result = await Task.Run(() => ReadGitColumnsAsync(folder, columns, enabled, read.Token), read.Token);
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
            gitPaths = result.Paths;
            GitFeedback.Text = string.Join(" ", new[] { notice, result.Error }.OfType<string>());
            if (GitFeedback.Text.Length == 0)
            {
                GitFeedback.Text = gitStatus switch
                {
                    { } status when status.Files.Any(file => file.Conflict) =>
                        "Select a conflicted file and choose Resolve in editor.",
                    { IsMerging: true } => "Conflicts cleared. Review staged files and commit the merge.",
                    { Ahead: > 0, Behind: > 0, Files.Count: 0 } => "Review Incoming, then choose Merge incoming.",
                    { Ahead: > 0, Behind: > 0 } => "Commit or stash working changes before merging incoming commits.",
                    _ => "",
                };
            }
            ShowGitStatus();
            GitStatusChanged?.Invoke();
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
                UpdateGitButtons();
            }
        }
    }

    private static async Task<GitBrowserState> ReadGitColumnsAsync(string active, HashSet<string> columns,
        HashSet<string> enabled, CancellationToken token)
    {
        var paths = new GitPathStatus();
        var statuses = new Dictionary<string, GitStatus>(LocalPaths.Comparer);
        var result = new GitBrowserState(paths, null, null, null, null);
        foreach (string folder in columns.Prepend(active).Distinct(LocalPaths.Comparer))
        {
            bool isActive = LocalPaths.Comparer.Equals(folder, active);
            try
            {
                token.ThrowIfCancellationRequested();
                string? root = GitRepository.FindWorkingTreeRoot(folder);
                if (root is null)
                {
                    continue;
                }
                if (!enabled.Contains(root))
                {
                    if (isActive)
                    {
                        result = result with { PendingRoot = root };
                    }
                    continue;
                }

                GitRepository repository = await OpenEnabledGitAsync(root, token).ConfigureAwait(false);

                if (!statuses.TryGetValue(repository.Root, out GitStatus? status))
                {
                    status = await repository.StatusAsync(token).ConfigureAwait(false);
                    statuses.Add(repository.Root, status);
                    paths.Add(repository.Root, status);
                }
                if (isActive)
                {
                    result = result with { Repository = repository, Status = status };
                }
            }
            catch (Exception error) when (IsFileError(error))
            {
                if (isActive)
                {
                    result = result with { Error = error.Message };
                }
            }
        }
        return result;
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
                Text = $"{root}\n\nGit can run programs configured by the repository. Enable it only for folders you trust. This choice lasts until F-2 closes.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Enable Git",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !stopped)
        {
            enabledGitRoots.Add(root);
            UpdateGitFolder(navigation.Active?.Path, force: true);
        }
    }

    private sealed record GitBrowserState(GitPathStatus Paths, GitRepository? Repository, GitStatus? Status,
        string? Error, string? PendingRoot);

    private void ShowGitStatus()
    {
        bool found = gitRepository is not null && gitStatus is not null;
        GitEnable.Visibility = pendingGitRoot is null ? Visibility.Collapsed : Visibility.Visible;
        GitFileControls.Visibility = GitFileArea.Visibility = GitCommitRow.Visibility =
            found ? Visibility.Visible : Visibility.Collapsed;
        if (gitRepository is { } repository && gitStatus is { } status)
        {
            GitBranch.Text = $"{FolderName(repository.Root)} · {(status.Detached ? "Detached HEAD" : status.Branch)}";
            ToolTipService.SetToolTip(GitBranch, repository.Root);
            GitTracking.Text = status.IsMerging ? "Merge in progress" : status.Upstream is null ? "No tracked branch"
                : $"{status.Upstream}   ↑ {status.Ahead:N0} to push   ↓ {status.Behind:N0} to pull";
            ToolTipService.SetToolTip(GitTracking, GitTracking.Text);
            int view = Math.Max(0, GitFileView.SelectedIndex);
            updatingGitFiles = true;
            try
            {
                GitFileView.SelectedIndex = -1;
                GitChangesView.Content = $"Changes ({status.Files.Count(file => file.IsChanged):N0})";
                GitStagedView.Content = $"Staged ({status.Files.Count(file => file.IsStaged):N0})";
                GitOutgoingView.Content = $"Outgoing ({status.Outgoing.Count:N0})";
                GitIncomingView.Content = $"Incoming ({status.Incoming.Count:N0})";
                GitFileView.SelectedIndex = view;
            }
            finally
            {
                updatingGitFiles = false;
            }
        }
        else
        {
            GitBranch.Text = "Git";
            GitTracking.Text = pendingGitRoot is not null ? $"Git is off for {FolderName(pendingGitRoot)}"
                : GitFeedback.Text.Length == 0 ? "This folder is outside a Git repository" : "";
        }
        ShowGitFiles();
    }

    private void ShowGitFiles()
    {
        string? selected = (GitFiles.SelectedItem as GitDisplayFile)?.Path;
        GitDisplayFile[] rows = [];
        if (gitStatus is { } status)
        {
            rows = GitFileView.SelectedIndex switch
            {
                1 => status.Files.Where(file => file.IsStaged).Select(file => Describe(file, staged: true)).ToArray(),
                2 => status.Outgoing.Select(path => new GitDisplayFile(path, "Outgoing")).ToArray(),
                3 => status.Incoming.Select(path => new GitDisplayFile(path, "Incoming")).ToArray(),
                _ => status.Files.Where(file => file.IsChanged).OrderByDescending(file => file.Conflict)
                    .Select(file => Describe(file, staged: false)).ToArray(),
            };
        }
        updatingGitFiles = true;
        try
        {
            GitFiles.ItemsSource = rows;
            GitFiles.SelectedItem = rows.FirstOrDefault(row => StringComparer.Ordinal.Equals(row.Path, selected));
        }
        finally
        {
            updatingGitFiles = false;
        }
        GitNoFiles.Text = rows.Length == 0 ? GitFileView.SelectedIndex switch
        {
            1 => "Nothing staged",
            2 => "No outgoing files",
            3 => "No incoming files",
            _ => "No working tree changes",
        } : "";
        UpdateGitButtons();
        _ = ShowGitPreviewAsync();
    }

    private static GitDisplayFile Describe(GitChange file, bool staged) =>
        new(file.Path, file.Conflict ? "Conflict" : (staged ? file.Index : file.Worktree) switch
        {
            'A' => "Added",
            'D' => "Deleted",
            'T' => "Type changed",
            '?' => "Untracked",
            _ => "Modified",
        }, file.Conflict, file.Index == '?');

    private void UpdateGitButtons()
    {
        if (GitCommit is null || updatingGitFiles)
        {
            return;
        }
        bool ready = gitRead is null && !gitWriting && !IsTransferring;
        GitRefresh.IsEnabled = ready;
        GitEnable.IsEnabled = ready;
        GitFileView.IsEnabled = ready;
        bool canSync = ready && gitStatus is { Detached: false, Upstream: not null };
        GitFetch.IsEnabled = canSync;
        bool diverged = gitStatus is { IsMerging: false, Ahead: > 0, Behind: > 0 };
        GitPull.Content = diverged ? "Merge incoming" : "Pull";
        ToolTipService.SetToolTip(GitPull, diverged ? "Merge reviewed incoming commits and pause before committing"
            : "Fast-forward a clean branch");
        GitPull.IsEnabled = canSync && gitStatus is { IsMerging: false, Behind: > 0, Files.Count: 0 };
        GitPush.IsEnabled = canSync && gitStatus is { IsMerging: false, Ahead: > 0, Behind: 0 } currentBranch &&
            currentBranch.Files.All(file => !file.Conflict);
        GitCommit.Content = gitStatus?.IsMerging == true ? "Commit merge" : "Commit staged";
        GitCommit.IsEnabled = ready && gitStatus is { Detached: false } status &&
            (status.IsMerging || status.Files.Any(file => file.IsStaged)) && status.Files.All(file => !file.Conflict) &&
            !string.IsNullOrWhiteSpace(GitMessage.Text);
        GitStageButton.Content = GitFileView.SelectedIndex == 1 ? "Unstage"
            : GitFiles.SelectedItem is GitDisplayFile { Conflict: true } ? "Resolve in editor" : "Stage";
        GitStageButton.Visibility = GitFileView.SelectedIndex <= 1 ? Visibility.Visible : Visibility.Collapsed;
        GitStageButton.IsEnabled = ready && GitFiles.SelectedItem is GitDisplayFile;
        bool changesView = GitFileView.SelectedIndex == 0;
        GitStageAllButton.Visibility = changesView ? Visibility.Visible : Visibility.Collapsed;
        GitStageAllButton.IsEnabled = changesView && ready && gitStatus is { } current &&
            current.Files.Any(file => file.IsChanged) && current.Files.All(file => !file.Conflict);
    }

    private void GitViewChanged(object sender, SelectionChangedEventArgs args)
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
            GitFiles.SelectedItem is not GitDisplayFile { Conflict: false } file ||
            !LocalPaths.Comparer.Equals(gitFolder, navigation.Active?.Path))
        {
            GitPreviewChanged?.Invoke(null);
            return;
        }

        var view = (GitDiffView)GitFileView.SelectedIndex;
        using var read = new CancellationTokenSource();
        gitDiffRead = read;
        GitPreviewChanged?.Invoke(new(file.Path, view, "Loading diff…"));
        try
        {
            string patch = await Task.Run(() => repository.DiffAsync(file.Path, view, file.Untracked, read.Token), read.Token);
            if (!read.IsCancellationRequested)
            {
                GitPreviewChanged?.Invoke(new(file.Path, view,
                    patch.Length > 0 ? patch : "No differences to show."));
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
        if (GitFiles.SelectedItem is GitDisplayFile file)
        {
            if (file.Conflict)
            {
                OpenSelectedConflict();
                return;
            }
            bool unstage = GitFileView.SelectedIndex == 1;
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
            if (root is null || !enabledGitRoots.Contains(root))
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
            MarkGitChanged();
        }
    }

    private async void StageAllGit(object sender, RoutedEventArgs args) =>
        await RunGitAction("Staged all changes.", (repository, _) => repository.StageAllAsync());

    private async void CommitGit(object sender, RoutedEventArgs args)
    {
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

    private async void FetchGit(object sender, RoutedEventArgs args) =>
        await RunGitAction("Fetched the tracked remote.", (repository, status) => repository.FetchAsync(status.Branch));

    private async void PullGit(object sender, RoutedEventArgs args)
    {
        if (HasUnsavedDocuments?.Invoke() == true)
        {
            GitFeedback.Text = "Save open edits before pulling or merging.";
            return;
        }
        bool merge = gitStatus is { Ahead: > 0, Behind: > 0 };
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

    private async void PushGit(object sender, RoutedEventArgs args) =>
        await RunGitAction("Pushed commits.", (repository, status) => repository.PushAsync(status));

    private async Task RunGitAction(string success, Func<GitRepository, GitStatus, Task> action)
    {
        if (gitRepository is not { } repository || gitStatus is not { } status ||
            gitFolder is not { } folder || gitRead is not null || gitWriting || IsTransferring ||
            navigationRequests.Count > 0 || IsEditorBusy?.Invoke() == true ||
            !LocalPaths.Comparer.Equals(navigation.Active?.Path, folder))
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
            await action(repository, status);
        }
        catch (Exception error) when (IsFileError(error))
        {
            message = error.Message;
        }
        finally
        {
            IsTransferring = false;
            gitStale = false;
            await LoadGitAsync(navigation.Active?.Path ?? folder,
                navigation.Columns.Select(column => column.Path).ToHashSet(LocalPaths.Comparer), message);
            gitWriting = false;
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

    private sealed record GitDisplayFile(string Path, string State, bool Conflict = false, bool Untracked = false)
    {
        public override string ToString() => Path;
    }
}
