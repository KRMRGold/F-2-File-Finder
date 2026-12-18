using System.Text.Json;
using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;

namespace F2.App;

public sealed partial class BrowserPane
{
    private static string GitSearchFoldersPath =>
        Path.Combine(Path.GetDirectoryName(GitTrustFolder)!, "git-search-folders.json");

    private readonly Dictionary<string, GitRepositoryRow> overviewRows = new(LocalPaths.Comparer);
    private CancellationTokenSource? overviewRead;
    private bool gitOverviewMode = true;
    private bool overviewLoaded;
    private bool choosingSearchFolder;
    private string overviewNote = "";

    private bool CanUseOverview => !stopped && gitOverviewMode && GitPanel.Visibility == Visibility.Visible &&
        overviewRead is null && !gitWriting && !IsTransferring && !hiddenOverviewChanging;

    private void ShowRepositoryOverview()
    {
        gitOverviewMode = true;
        gitRead?.Cancel();
        DismissGitPreview();
        GitDetails.Visibility = Visibility.Collapsed;
        GitOverview.Visibility = Visibility.Visible;
        LoadHiddenGitRepositories();
        RenderGitOverview();
        if (!overviewLoaded)
        {
            _ = LoadGitOverviewAsync(checkRemotes: false);
        }
    }

    private void ReturnToGitOverview(object sender, RoutedEventArgs args)
    {
        if (!gitWriting && !IsTransferring)
        {
            ShowRepositoryOverview();
        }
    }

    private static string[] ReadGitSearchFolders() =>
        File.Exists(GitSearchFoldersPath)
            ? JsonSerializer.Deserialize<string[]>(File.ReadAllText(GitSearchFoldersPath)) ?? []
            : [];

    private async void AddGitSearchFolder(object sender, RoutedEventArgs args)
    {
        if (!CanUseOverview || choosingSearchFolder) return;
        choosingSearchFolder = true;
        try
        {
            var folder = await new FolderPicker(OwnerId).PickSingleFolderAsync();
            if (folder is null || !CanUseOverview) return;
            string path = LocalPaths.Normalize(folder.Path);
            await Task.Run(() =>
            {
                LocalPaths.RequireOrdinaryPath(path);
                string[] folders = ReadGitSearchFolders();
                if (folders.Contains(path, LocalPaths.Comparer)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(GitSearchFoldersPath)!);
                string temp = GitSearchFoldersPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temp, JsonSerializer.Serialize(folders.Append(path)));
                    File.Move(temp, GitSearchFoldersPath, overwrite: true);
                }
                finally
                {
                    File.Delete(temp);
                }
            });
            await LoadGitOverviewAsync(checkRemotes: false);
        }
        catch (Exception error) when (IsFileError(error) || error is JsonException)
        {
            GitOverviewNote.Text = error.Message;
        }
        finally
        {
            choosingSearchFolder = false;
        }
    }

    private async void RefreshGitOverview(object sender, RoutedEventArgs args) =>
        await LoadGitOverviewAsync(checkRemotes: false, manualRefresh: true);

    private async void CheckGitRemotes(object sender, RoutedEventArgs args) =>
        await LoadGitOverviewAsync(checkRemotes: true);

    private async Task LoadGitOverviewAsync(bool checkRemotes, bool manualRefresh = false)
    {
        if (!CanUseOverview) return;
        using var read = new CancellationTokenSource();
        overviewRead = read;
        string[] openFolders = navigation.Columns.Select(column => column.Path).Concat(LoadPins()).ToArray();
        string[] knownRoots = overviewRows.Keys.ToArray();
        IReadOnlySet<string> hiddenRoots = hiddenOverviewRoots;
        UpdateGitOverviewButtons();
        GitOverviewNote.Text = checkRemotes ? "Checking tracked remotes…"
            : manualRefresh ? "Refreshing local repositories…" : "Reading local repositories…";
        try
        {
            var result = await Task.Run(
                () => ReadGitOverviewAsync(openFolders, knownRoots, hiddenRoots, checkRemotes, read.Token), read.Token);
            if (stopped || read.IsCancellationRequested) return;
            overviewRows.Clear();
            foreach (GitRepositoryRow row in result.Rows)
            {
                overviewRows.Add(row.Root, row);
            }
            overviewLoaded = true;
            overviewNote = string.Join(" ", new[]
            {
                checkRemotes ? $"Checked {result.Fetched:N0} tracked remotes." : null,
                manualRefresh ? $"Local repositories refreshed at {DateTime.Now:t}." : null,
                result.Incomplete ? "Scan was partial. Some folders could not be read or the scan limit was reached." : null,
                result.Rows.Length == 0 ? "Scan a folder that contains your projects." : "Ahead and behind counts use the last fetch.",
            }.OfType<string>());
            UpdateGitPathBadges();
            RenderGitOverview();
            ScheduleRender(immediate: true);
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested) { }
        catch (Exception error) when (IsFileError(error) || error is JsonException)
        {
            overviewNote = error.Message;
        }
        finally
        {
            overviewRead = null;
            UpdateGitOverviewButtons();
            GitOverviewNote.Text = overviewNote;
        }
    }

    private static async Task<(GitRepositoryRow[] Rows, int Fetched, bool Incomplete)> ReadGitOverviewAsync(
        string[] openFolders, string[] knownRoots, IReadOnlySet<string> hiddenRoots, bool checkRemotes,
        CancellationToken token)
    {
        var roots = new HashSet<string>(RememberedRepositories(), LocalPaths.Comparer);
        var discovery = checkRemotes
            ? new GitDiscoveryResult([], false)
            : GitRepositoryDiscovery.Scan(ReadGitSearchFolders(), token);
        roots.UnionWith(discovery.Roots);
        roots.UnionWith(knownRoots);
        foreach (string folder in openFolders.Distinct(LocalPaths.Comparer))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (GitRepository.FindWorkingTreeRoot(LocalPaths.Normalize(folder)) is { } root)
                {
                    roots.Add(root);
                }
            }
            catch (Exception error) when (IsFileError(error)) { }
        }

        var rows = new List<GitRepositoryRow>(roots.Count);
        int fetched = 0;
        foreach (string root in roots.Order(LocalPaths.Comparer))
        {
            token.ThrowIfCancellationRequested();
            GitStatus? status = null;
            string? message = null;
            try
            {
                var location = GitRepositoryDiscovery.Inspect(root);
                if (location != GitLocationState.Present)
                {
                    bool missing = location == GitLocationState.Missing;
                    message = missing ? "Repository missing" : "Unavailable · check access or reconnect drive";
                    rows.Add(MakeOverviewRow(root, null, message) with { Missing = missing, Unavailable = true });
                    continue;
                }
                var approval = GitApprovals.Check(root);
                if (approval == GitApproval.Approved)
                {
                    var repository = await OpenEnabledGitAsync(root, token).ConfigureAwait(false);
                    status = await repository.StatusAsync(token).ConfigureAwait(false);
                    if (checkRemotes && !hiddenRoots.Contains(root) && CanFetchOverview(status))
                    {
                        await repository.FetchAsync(status.Branch, token).ConfigureAwait(false);
                        fetched++;
                        status = await repository.StatusAsync(token).ConfigureAwait(false);
                    }
                }
                else if (!LocalPaths.Comparer.Equals(GitRepository.FindWorkingTreeRoot(root), root))
                {
                    message = "Repository unavailable";
                }
                else message = ApprovalNotice(approval);
            }
            catch (Exception error) when (IsFileError(error))
            {
                message = error.Message;
            }
            rows.Add(MakeOverviewRow(root, status, message));
        }
        return (rows.ToArray(), fetched, discovery.Incomplete);
    }

    private static bool CanFetchOverview(GitStatus status) =>
        !status.Detached && status.Upstream is not null;

    private static GitRepositoryRow MakeOverviewRow(string root, GitStatus? status, string? error = null)
    {
        if (status is null)
        {
            return new GitRepositoryRow(root, error ?? "Enable Git to see status", null, error, Priority: 2);
        }

        var details = new List<string> { status.Branch };
        int staged = status.Files.Count(file => file.IsStaged);
        int changed = status.Files.Count(file => file.IsChanged && !file.Conflict);
        int conflicts = status.Files.Count(file => file.Conflict);
        if (conflicts > 0) details.Add($"{conflicts:N0} conflicted");
        if (status.IsMerging) details.Add("Merging");
        if (status.IsRebasing) details.Add("Rebasing");
        if (staged > 0) details.Add($"{staged:N0} staged");
        if (changed > 0) details.Add($"{changed:N0} changed");
        if (status.Ahead > 0) details.Add($"↑ {status.Ahead:N0} outgoing");
        if (status.Behind > 0) details.Add($"↓ {status.Behind:N0} incoming");
        bool pending = details.Count > 1;
        if (status.Upstream is null && !status.Detached) details.Add("No tracked branch");
        if (!pending && (status.Upstream is not null || status.Detached)) details.Add("Clean");
        if (error is not null) details.Add("Remote check failed");
        return new GitRepositoryRow(root, string.Join(" · ", details), status,
            error, Priority: pending || error is not null ? 0 : 1);
    }

    private void RenderGitOverview()
    {
        ShowFilteredGitOverview();
        GitOverviewNote.Text = overviewNote;
        UpdateGitOverviewButtons();
    }

    private void FilterGitOverview(object sender, TextChangedEventArgs args)
    {
        if (GitOverviewList is not null && GitOverviewEmpty is not null) ShowFilteredGitOverview();
    }

    private void ShowFilteredGitOverview()
    {
        string query = GitOverviewFilter.Text.Trim();
        GitRepositoryRow[] rows = overviewRows.Values
            .Where(row => !hiddenOverviewRoots.Contains(row.Root) &&
                (row.Root.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 row.Summary.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(row => row.Priority).ThenBy(row => row.Title, LocalPaths.Comparer)
            .ThenBy(row => row.Root, LocalPaths.Comparer).ToArray();
        var selected = GitOverviewList.SelectedItems.OfType<GitRepositoryRow>()
            .Select(row => row.Root).ToHashSet(LocalPaths.Comparer);
        EndGitSelectionDrag();
        GitOverviewList.ItemsSource = rows;
        foreach (GitRepositoryRow row in rows.Where(row => selected.Contains(row.Root)))
        {
            GitOverviewList.SelectedItems.Add(row);
        }
        UpdateGitOverviewSelection();
        GitOverviewEmpty.Text = "";
        if (rows.Length == 0)
        {
            if (overviewRows.Count > 0 && overviewRows.Keys.All(hiddenOverviewRoots.Contains))
            {
                GitOverviewEmpty.Text = "All repositories are hidden";
            }
            else if (query.Length > 0)
            {
                GitOverviewEmpty.Text = "No matching repositories";
            }
        }
    }

    private void UpdateGitOverviewButtons()
    {
        GitScanButton.IsEnabled = GitOverviewRefresh.IsEnabled = CanUseOverview;
        GitOverviewRefresh.Content = overviewRead is null ? "Refresh" : "Refreshing…";
        GitOverviewClose.IsEnabled = !gitWriting && !IsTransferring;
        GitCheckRemotes.IsEnabled = CanUseOverview && overviewRows.Values.Any(row =>
            !hiddenOverviewRoots.Contains(row.Root) && row.Status is { } status && CanFetchOverview(status));
        int missingCount = overviewRows.Values.Count(row => row.Missing);
        GitRemoveMissing.Visibility = missingCount == 0 ? Visibility.Collapsed : Visibility.Visible;
        GitRemoveMissing.IsEnabled = CanUseOverview;
        GitRemoveMissing.Content = $"Remove missing ({missingCount})";
        GitHiddenButton.IsEnabled = CanUseOverview && hiddenOverviewRoots.Count > 0;
        GitHiddenButton.Content = hiddenOverviewRoots.Count > 0 ? $"Hidden ({hiddenOverviewRoots.Count:N0})" : "Hidden";
        UpdateGitOverviewSelection();
    }

    private async void OpenGitOverviewFolder(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (!CanUseOverview || sender is not FrameworkElement { DataContext: GitRepositoryRow row }) return;
        args.Handled = true;
        ColumnNavigation? existing = navigation.Columns.FirstOrDefault(column => LocalPaths.Comparer.Equals(column.Path, row.Root));
        if (existing is null)
        {
            await OpenPathAsync(row.Root, navigation.Active, FolderOpenMode.Adjacent);
            return;
        }

        SetActive(existing);
        var pane = GetColumn(existing);
        pane.Panel.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        pane.Heading.Focus(FocusState.Programmatic);
    }

    private void ReviewGitOverviewRow(object sender, RoutedEventArgs args)
    {
        if (CanUseOverview && sender is FrameworkElement { DataContext: GitRepositoryRow row })
        {
            if (row.Missing) _ = RemoveMissingAsync([row.Root]);
            else if (row.Unavailable) _ = LoadGitOverviewAsync(checkRemotes: false, manualRefresh: true);
            else SelectGitRepository(row.Root);
        }
    }

    private void UpdateGitPathBadges()
    {
        var paths = new GitPathStatus();
        foreach (GitRepositoryRow row in overviewRows.Values)
        {
            if (row.Status is { } status) paths.Add(row.Root, status);
        }
        gitPaths = paths;
        GitStatusChanged?.Invoke();
    }

    private sealed record GitRepositoryRow(string Root, string Summary, GitStatus? Status,
        string? Error, int Priority)
    {
        public bool Missing { get; init; }
        public bool Unavailable { get; init; }
        public string Title => FolderName(Root);
        public string ReviewLabel => Missing ? "Remove" : Unavailable ? "Retry" : Status is null && Error is null ? "Set up" : "Review";
        public string Tooltip => Error is null ? Root : $"{Root}\n{Error}";
        public string? SyncBlocker(GitSyncDirection direction) =>
            Error is not null ? $"{Error} Refresh or open Review." :
            Status is { } status ? status.SyncSkipReason(direction) : "Enable Git for this repository first.";
        public bool CanPull => SyncBlocker(GitSyncDirection.Pull) is null;
        public string? CommitBlocker => Error ?? (Status is null ? "Enable Git first." : Status.CommitBlocker);
        public bool CanPush => CommitBlocker is null || SyncBlocker(GitSyncDirection.Push) is null;
        public string PullHint => SyncBlocker(GitSyncDirection.Pull) ?? $"Fetch and fast-forward {Title}";
        public string PushHint => CommitBlocker is null ? "Review changes, commit or push" : SyncBlocker(GitSyncDirection.Push) ?? $"Push outgoing commits from {Title}";
    }
}
