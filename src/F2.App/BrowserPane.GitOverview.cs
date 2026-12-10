using System.Text.Json;
using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
        overviewRead is null && !gitWriting && !IsTransferring;

    private void ShowRepositoryOverview()
    {
        gitOverviewMode = true;
        gitRead?.Cancel();
        DismissGitPreview();
        GitDetails.Visibility = Visibility.Collapsed;
        GitOverview.Visibility = Visibility.Visible;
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
        await LoadGitOverviewAsync(checkRemotes: false);

    private async void CheckGitRemotes(object sender, RoutedEventArgs args) =>
        await LoadGitOverviewAsync(checkRemotes: true);

    private async Task LoadGitOverviewAsync(bool checkRemotes)
    {
        if (!CanUseOverview) return;
        using var read = new CancellationTokenSource();
        overviewRead = read;
        string[] openFolders = navigation.Columns.Select(column => column.Path).Concat(LoadPins()).ToArray();
        string[] knownRoots = overviewRows.Keys.ToArray();
        UpdateGitOverviewButtons();
        GitOverviewNote.Text = checkRemotes ? "Checking tracked remotes…" : "Reading local repositories…";
        try
        {
            var result = await Task.Run(() => ReadGitOverviewAsync(openFolders, knownRoots, checkRemotes, read.Token), read.Token);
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
        string[] openFolders, string[] knownRoots, bool checkRemotes, CancellationToken token)
    {
        var roots = new HashSet<string>(RememberedRepositories(), LocalPaths.Comparer);
        var discovery = checkRemotes
            ? new GitDiscoveryResult([], false)
            : GitRepositoryDiscovery.Scan(ReadGitSearchFolders(), token);
        roots.UnionWith(discovery.Roots);
        roots.UnionWith(knownRoots.Where(Directory.Exists));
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
                if (!Directory.Exists(root))
                {
                    message = "Folder unavailable";
                }
                else if (IsGitEnabled(root))
                {
                    var repository = await OpenEnabledGitAsync(root, token).ConfigureAwait(false);
                    status = await repository.StatusAsync(token).ConfigureAwait(false);
                    if (checkRemotes && CanFetchOverview(status))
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

    private static string? OverviewSyncAction(GitStatus status)
    {
        if (!CanFetchOverview(status) || status.IsMerging || status.IsRebasing || status.Files.Any(file => file.Conflict))
        {
            return null;
        }
        return status switch
        {
            { Ahead: > 0, Behind: 0, HasHead: true } => "Push",
            { Ahead: 0, Behind: > 0, Files.Count: 0 } => "Pull",
            _ => null,
        };
    }

    private static GitRepositoryRow MakeOverviewRow(string root, GitStatus? status, string? error = null)
    {
        if (status is null)
        {
            return new GitRepositoryRow(root, error ?? "Enable Git to see status", null, null, error, Priority: 2);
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
            error is null ? OverviewSyncAction(status) : null, error, Priority: pending || error is not null ? 0 : 1);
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
            .Where(row => row.Root.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                          row.Summary.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(row => row.Priority).ThenBy(row => row.Title, LocalPaths.Comparer)
            .ThenBy(row => row.Root, LocalPaths.Comparer).ToArray();
        GitOverviewList.ItemsSource = rows;
        GitOverviewEmpty.Text = query.Length > 0 && rows.Length == 0 ? "No matching repositories" : "";
    }

    private void UpdateGitOverviewButtons()
    {
        GitScanButton.IsEnabled = GitOverviewRefresh.IsEnabled = CanUseOverview;
        GitOverviewClose.IsEnabled = !gitWriting && !IsTransferring;
        GitCheckRemotes.IsEnabled = CanUseOverview &&
            overviewRows.Values.Any(row => row.Status is { } status && CanFetchOverview(status));
    }

    private void ReviewGitOverviewRow(object sender, RoutedEventArgs args)
    {
        if (CanUseOverview && sender is FrameworkElement { DataContext: GitRepositoryRow row })
        {
            SelectGitRepository(row.Root);
        }
    }

    private async void SyncGitOverviewRow(object sender, RoutedEventArgs args)
    {
        if (!CanUseOverview || sender is not FrameworkElement
            { DataContext: GitRepositoryRow { Status: { } reviewed, SyncLabel: { } action } row })
        {
            return;
        }

        bool pull = action == "Pull";
        if (pull && HasUnsavedDocuments?.Invoke() == true)
        {
            GitOverviewNote.Text = "Save open edits before pulling.";
            return;
        }

        string summary = pull
            ? $"Fetch and fast-forward from {reviewed.Upstream}. {CommitCount(reviewed.Behind)} incoming at last fetch."
            : $"Push {CommitCount(reviewed.Ahead)} to {reviewed.Upstream}.";
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"{action} {row.Title}",
            Content = new TextBlock { Text = $"{row.Root}\n{reviewed.Branch}\n\n{summary}", TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || !CanUseOverview ||
            overviewRows.GetValueOrDefault(row.Root) != row || navigationRequests.Count > 0 ||
            IsEditorBusy?.Invoke() == true || (pull && HasUnsavedDocuments?.Invoke() == true))
        {
            return;
        }

        gitWriting = IsTransferring = true;
        UpdateGitOverviewButtons();
        Render();
        GitOverviewNote.Text = pull ? $"Pulling {row.Title}…" : $"Pushing {row.Title}…";
        try
        {
            await Task.Run(async () =>
            {
                if (!IsGitEnabled(row.Root))
                {
                    throw new IOException("Open Review to enable Git again.");
                }
                var repository = await OpenEnabledGitAsync(row.Root).ConfigureAwait(false);
                GitStatus latest = await repository.StatusAsync().ConfigureAwait(false);
                if (OverviewSyncAction(latest) != action || latest.Branch != reviewed.Branch ||
                    latest.Head != reviewed.Head || latest.Upstream != reviewed.Upstream ||
                    latest.UpstreamTip != reviewed.UpstreamTip || latest.Ahead != reviewed.Ahead ||
                    latest.Behind != reviewed.Behind)
                {
                    throw new IOException("The branch changed. Review the updated repository before syncing.");
                }
                if (pull)
                {
                    await repository.PullAsync(latest).ConfigureAwait(false);
                }
                else
                {
                    await repository.PushAsync(latest).ConfigureAwait(false);
                }
            });
            if (pull && !stopped)
            {
                foreach (string path in listings.Keys.Where(path => ContainsPath(row.Root, path)).ToArray())
                {
                    InvalidateListing(path);
                }
            }
            overviewNote = pull ? $"Pulled {row.Title}." : $"Pushed {row.Title}.";
        }
        catch (Exception error) when (IsFileError(error))
        {
            overviewNote = error.Message;
        }
        finally
        {
            if (!stopped)
            {
                var result = await Task.Run(() => ReadGitRepositoryAsync(row.Root, CancellationToken.None));
                overviewRows[row.Root] = LocalPaths.Comparer.Equals(result.Root, row.Root)
                    ? MakeOverviewRow(row.Root, result.Status, result.Error)
                    : MakeOverviewRow(row.Root, null, "Repository unavailable");
            }
            gitWriting = IsTransferring = false;
            if (!stopped)
            {
                UpdateGitPathBadges();
                RenderGitOverview();
                Render();
            }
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

    private sealed record GitRepositoryRow(string Root, string Summary, GitStatus? Status, string? SyncLabel,
        string? Error, int Priority)
    {
        public string Title => FolderName(Root);
        public string ReviewLabel => Status is null && Error is null ? "Set up" : "Review";
        public string Tooltip => Error is null ? Root : $"{Root}\n{Error}";
        public Visibility SyncVisibility => SyncLabel is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
