using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace F2.App;

public sealed partial class BrowserPane
{
    private bool confirmingOverviewSync;
    private readonly GitBatchLog batchLog = new();

    private void GitOverviewSelectionChanged(object sender, SelectionChangedEventArgs args) =>
        UpdateGitOverviewSelection();

    private void UpdateGitOverviewSelection()
    {
        if (GitOverviewList is null || GitSelectionCount is null) return;
        int count = GitOverviewList.SelectedItems.Count;
        bool ready = CanUseOverview && !confirmingOverviewSync;
        GitSelectShown.Content = count > 0 && count == GitOverviewList.Items.Count ? "Clear selection" : "Select shown";
        GitSelectShown.IsEnabled = ready && GitOverviewList.Items.Count > 0;
        GitBatchPull.IsEnabled = GitBatchPush.IsEnabled = ready &&
            GitOverviewList.SelectedItems.OfType<GitRepositoryRow>().Any(row => !row.Unavailable);
        GitLogButton.IsEnabled = ready && batchLog.Reports.Count > 0;
        GitSelectionCount.Text = count > 0 ? $"{count:N0} selected" : "";
    }

    private void ToggleGitOverviewSelection(object sender, RoutedEventArgs args)
    {
        if (!CanUseOverview || confirmingOverviewSync) return;
        if (GitOverviewList.SelectedItems.Count == GitOverviewList.Items.Count)
        {
            GitOverviewList.SelectedItems.Clear();
        }
        else
        {
            GitOverviewList.SelectAll();
        }
    }

    private async void PullGitSelection(object sender, RoutedEventArgs args) =>
        await SyncOverviewAsync(GetOverviewSelection(), GitSyncDirection.Pull, batch: true);

    private async void PushGitSelection(object sender, RoutedEventArgs args) =>
        await SyncOverviewAsync(GetOverviewSelection(), GitSyncDirection.Push, batch: true);

    private GitRepositoryRow[] GetOverviewSelection() =>
        GitOverviewList.SelectedItems.OfType<GitRepositoryRow>().OrderBy(row => row.Root, LocalPaths.Comparer).ToArray();

    private async void SyncGitOverviewRow(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: GitRepositoryRow { SyncLabel: { } label } row })
        {
            await SyncOverviewAsync([row], label == "Pull" ? GitSyncDirection.Pull : GitSyncDirection.Push, batch: false);
        }
    }

    private async Task SyncOverviewAsync(GitRepositoryRow[] rows, GitSyncDirection direction, bool batch)
    {
        if (!CanUseOverview || confirmingOverviewSync || rows.Length == 0) return;
        bool pull = direction == GitSyncDirection.Pull;
        string action = pull ? "Pull" : "Push";
        if (pull && HasUnsavedDocuments?.Invoke() == true)
        {
            GitOverviewNote.Text = "Save open edits before pulling.";
            return;
        }

        OverviewSyncPlan[] plan = rows.Select(row => MakeOverviewSyncPlan(row, direction)).ToArray();
        confirmingOverviewSync = true;
        UpdateGitOverviewSelection();
        try
        {
            if (!plan.Any(item => item.SkipReason is null))
            {
                var skipped = plan.Select(item => item.Skip(item.SkipReason!)).ToArray();
                if (batch) await RecordBatchAsync(action, skipped);
                else GitOverviewNote.Text = skipped[0].Message;
                return;
            }

            string title = batch ? $"{action} selected repositories" : $"{action} {rows[0].Title}";
            string explanation = pull
                ? "Fetch and fast-forward eligible branches. Incoming counts are from the last check."
                : "Push the reviewed outgoing commits to each tracked branch.";
            string review = string.Join("\n\n", plan.Select(item => $"{item.Row.Root}\n{item.Description}"));
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = title,
                Content = ScrollableGitText($"{explanation}\n\n{review}"),
                PrimaryButtonText = action,
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !CanUseOverview ||
                navigationRequests.Count > 0 || IsEditorBusy?.Invoke() == true ||
                (pull && HasUnsavedDocuments?.Invoke() == true))
            {
                return;
            }

            var results = new List<GitBatchResult>(plan.Length);
            gitWriting = IsTransferring = true;
            UpdateGitOverviewButtons();
            Render();
            try
            {
                foreach (OverviewSyncPlan item in plan)
                {
                    if (stopped) return;
                    string? skip = item.SkipReason;
                    if (skip is null && overviewRows.GetValueOrDefault(item.Row.Root) != item.Row)
                    {
                        skip = "Repository status changed since review.";
                    }
                    if (skip is null && pull && HasUnsavedDocuments?.Invoke() == true)
                    {
                        skip = "Save open edits before pulling.";
                    }
                    if (skip is not null)
                    {
                        results.Add(item.Skip(skip));
                        continue;
                    }

                    GitOverviewNote.Text = $"{(pull ? "Pulling" : "Pushing")} {item.Row.Title} ({results.Count + 1:N0} of {plan.Length:N0})…";
                    results.Add(await ExecuteOverviewSyncAsync(item, direction));
                }
            }
            finally
            {
                gitWriting = IsTransferring = false;
                if (!stopped)
                {
                    UpdateGitPathBadges();
                    overviewNote = batch ? new GitBatchReport(action, DateTime.Now, results).Summary : results.FirstOrDefault()?.Message ?? overviewNote;
                    RenderGitOverview();
                    Render();
                }
            }

            if (batch && !stopped)
            {
                await RecordBatchAsync(action, results);
            }
        }
        finally
        {
            confirmingOverviewSync = false;
            if (!stopped) UpdateGitOverviewSelection();
        }
    }

    private static OverviewSyncPlan MakeOverviewSyncPlan(GitRepositoryRow row, GitSyncDirection direction)
    {
        string? skip = row.Error is not null ? $"{row.Error} Refresh or open Review." :
            row.Status is { } status ? status.SyncSkipReason(direction) : "Enable Git for this repository first.";
        return new OverviewSyncPlan(row, direction, skip);
    }

    private async Task<GitBatchResult> ExecuteOverviewSyncAsync(OverviewSyncPlan item, GitSyncDirection direction)
    {
        GitRepositoryRow row = item.Row;
        bool pull = direction == GitSyncDirection.Pull;
        GitBatchResult result;
        try
        {
            string? skip = await Task.Run(async () =>
            {
                if (!IsGitEnabled(row.Root)) return "Enable Git for this repository again.";
                GitRepository repo = await OpenEnabledGitAsync(row.Root).ConfigureAwait(false);
                return await repo.SyncReviewedAsync(row.Status!, direction).ConfigureAwait(false);
            });
            result = skip is null
                ? new GitBatchResult(row.Root, GitBatchState.Succeeded, $"{(pull ? "Pulled" : "Pushed")} {row.Title}.")
                : item.Skip(skip);
        }
        catch (Exception error) when (IsFileError(error))
        {
            result = new GitBatchResult(row.Root, GitBatchState.Failed, error.Message);
        }

        if (stopped) return result;
        GitBrowserState refreshed = await Task.Run(() => ReadGitRepositoryAsync(row.Root, CancellationToken.None));
        if (stopped) return result;

        overviewRows[row.Root] = LocalPaths.Comparer.Equals(refreshed.Root, row.Root)
            ? MakeOverviewRow(row.Root, refreshed.Status, refreshed.Error)
            : MakeOverviewRow(row.Root, null, "Repository unavailable");

        if (pull && result.State != GitBatchState.Skipped)
        {
            foreach (string path in listings.Keys.Where(path => ContainsPath(row.Root, path)).ToArray())
            {
                InvalidateListing(path);
            }
            if (result.State == GitBatchState.Succeeded && refreshed.Status?.Head == row.Status!.Head)
            {
                result = result with { Message = $"{row.Title} was already up to date." };
            }
        }
        if (refreshed.Error is { } refreshError)
        {
            result = result with { Message = $"{result.Message}\nStatus refresh failed. {refreshError}" };
        }
        return result;
    }

    private async Task RecordBatchAsync(string action, IReadOnlyList<GitBatchResult> results)
    {
        batchLog.Add(action, results);
        overviewNote = GitOverviewNote.Text = batchLog.Reports[0].Summary;
        await ShowBatchLogAsync();
    }

    private async void OpenBatchLog(object sender, RoutedEventArgs args)
    {
        if (CanUseOverview && !confirmingOverviewSync && batchLog.Reports.Count > 0)
            await ShowBatchLogAsync();
    }

    private async Task ShowBatchLogAsync()
    {
        var reports = batchLog.Reports;
        var picker = new ComboBox
        {
            ItemsSource = reports.Select(r => $"{r.Finished:G} · {r.Action} ({r.Results.Count})").ToArray(),
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var issues = new CheckBox { Content = "Only skipped and failed" };
        var text = ScrollableGitText(reports[0].Describe(false));
        void Refresh()
        {
            if (picker.SelectedIndex < 0) return;
            ((TextBlock)text.Content).Text = reports[picker.SelectedIndex].Describe(issues.IsChecked == true);
            text.ChangeView(null, 0, null, true);
        }
        picker.SelectionChanged += (_, _) => Refresh();
        issues.Click += (_, _) => Refresh();
        await new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Batch log",
            Content = new StackPanel { Spacing = 6, Children = { picker, issues, text } },
            CloseButtonText = "Close",
        }.ShowAsync();
    }

    private static ScrollViewer ScrollableGitText(string value) => new()
    {
        MaxHeight = 320,
        Content = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
    };

    private sealed record OverviewSyncPlan(GitRepositoryRow Row, GitSyncDirection Direction, string? SkipReason)
    {
        public string Description
        {
            get
            {
                if (SkipReason is { } reason) return $"Skip · {reason}";
                GitStatus status = Row.Status!;
                return Direction == GitSyncDirection.Pull
                    ? $"{status.Branch} from {status.Upstream} · {CommitCount(status.Behind)} incoming at last check"
                    : $"{status.Branch} to {status.Upstream} · {CommitCount(status.Ahead)} outgoing";
            }
        }

        public GitBatchResult Skip(string reason) => new(Row.Root, GitBatchState.Skipped, reason);
    }
}
