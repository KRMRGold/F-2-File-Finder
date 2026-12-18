using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace F2.App;

public sealed partial class BrowserPane
{
    private sealed record StageChoice(string Path, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class PushDraft(GitRepositoryRow row)
    {
        public GitRepositoryRow Row { get; } = row;
        public string Message = "";
        public string Outgoing = "";
        public bool Skip;
        public HashSet<string> Selected = new(StringComparer.Ordinal);
        public bool HasSelection => Selected.Count > 0 || Row.Status?.Files.Any(f => f.IsStaged) == true;
        public bool WantsCommit => Message.Trim().Length > 0 || Selected.Count > 0;
        public bool CanCommit => HasSelection && Message.Trim().Length > 0 && Row.CommitBlocker is null;
        public bool CanSend => CanCommit && Row.Status!.PushCommitBlocker is null;
        public bool PushOnly => Row.SyncBlocker(GitSyncDirection.Push) is null;
        public bool Ready => !Skip && (WantsCommit ? CanSend : PushOnly);
        public string Reason => Skip ? "Skipped by you." :
            WantsCommit ? Row.CommitBlocker ?? Row.Status?.PushCommitBlocker ??
                (!HasSelection ? "Select files to commit." : "Enter a commit message.") :
            Row.SyncBlocker(GitSyncDirection.Push) ?? "";

        public OverviewSyncPlan Plan(bool commit, bool push) => new(Row, GitSyncDirection.Push, null,
            commit ? new GitCommitRequest(Message.Trim(), Selected.ToArray(), push) : null);
    }

    private async Task<OverviewSyncPlan[]?> ReviewPushAsync(GitRepositoryRow[] rows, bool batch)
    {
        rows = rows.OrderByDescending(row => row.CanPush).ToArray();
        var drafts = rows.Select(row => new PushDraft(row)).ToArray();
        var current = drafts[0];
        var picker = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Visibility = batch ? Visibility.Visible : Visibility.Collapsed,
            ItemsSource = rows.Select(row => row.Title + " · " + row.Summary).ToArray(),
            SelectedIndex = 0
        };
        var skip = new CheckBox { Content = "Skip this repository", Visibility = picker.Visibility };
        var branch = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var details = ScrollableGitText("");
        details.MaxHeight = 82;
        var stageAll = new Button { Content = "Stage all", FontSize = 12 };
        var count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        var files = new ListView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = batch && XamlRoot.Size.Height < 720 ? 120 : 160 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(files, "Changes to stage on commit");
        var message = new TextBox { PlaceholderText = "Commit message", MaxLength = 4000 };
        var hint = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var pushOnly = new Button { Content = "Push existing commits", Visibility = Visibility.Collapsed };
        var selection = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { stageAll, count } },
                files, message
            }
        };
        var content = new StackPanel
        {
            Width = Math.Clamp(XamlRoot.Size.Width - 100, 220, 460), Spacing = 6, Children = { picker, branch, details, skip, selection, hint, pushOnly }
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = batch ? "Push selected repositories" : $"Push {current.Row.Title}",
            Content = new ScrollViewer { Content = content, MaxHeight = Math.Max(220, XamlRoot.Size.Height - 210) },
            CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        bool loading = false;
        bool existingOnly = false;
        GitChange[] working = [];
        void Update()
        {
            var status = current.Row.Status;
            bool editable = current.Row.CommitBlocker is null;
            selection.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
            files.IsEnabled = message.IsEnabled = !current.Skip;
            stageAll.IsEnabled = !current.Skip && working.Length > 0;
            stageAll.Content = current.Selected.Count == working.Length && working.Length > 0 ? "Clear selection" : "Stage all";
            count.Text = $"{current.Selected.Count} of {working.Length} to stage";
            int ready = drafts.Count(d => d.Ready);
            bool incomplete = drafts.Any(d => !d.Skip && d.WantsCommit && !d.CanSend);
            bool committing = drafts.Any(d => d.Ready && d.WantsCommit);
            dialog.PrimaryButtonText = batch ? (committing ? "Commit & push all" : "Push all") :
                editable ? "Commit & push" : "Push";
            dialog.IsPrimaryButtonEnabled = batch ? ready > 0 && !incomplete : editable ? current.CanSend : current.PushOnly;
            dialog.SecondaryButtonText = !batch && editable ? "Commit" : "";
            dialog.IsSecondaryButtonEnabled = current.CanCommit;
            pushOnly.Visibility = !batch && editable && current.PushOnly ? Visibility.Visible : Visibility.Collapsed;
            string note = current.Skip ? "Skipped." :
                current.CanSend ? "Commit staged and selected changes, then push all outgoing commits." :
                current.PushOnly && !current.WantsCommit ? "Push existing commits only. Staged and working changes stay here." :
                editable && status!.PushCommitBlocker is null && !current.WantsCommit ?
                    "Choose changes and enter a message to commit. Staging happens on commit." :
                status?.PushCommitBlocker ?? current.Reason;
            hint.Text = batch ? $"{ready} of {drafts.Length} ready · {note}" : note;
            if (incomplete && batch && (!current.WantsCommit || current.CanSend || current.Skip))
                hint.Text = $"Finish or skip {drafts.First(d => !d.Skip && d.WantsCommit && !d.CanSend).Row.Title} before continuing.";
        }
        void ShowDetails()
        {
            var staged = current.Row.Status?.Files.Where(f => f.IsStaged).Select(f => f.Path).ToArray() ?? [];
            string text = current.Outgoing;
            if (staged.Length > 0)
                text += $"\nAlready staged · included in commit ({staged.Length})\n" + string.Join("\n", staged);
            ((TextBlock)details.Content).Text = text.Trim();
            details.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            details.ChangeView(null, 0, null, true);
        }
        async Task ShowDraftAsync(PushDraft draft)
        {
            loading = true;
            current = draft;
            var row = draft.Row;
            var status = row.Status;
            branch.Text = row.Root + "\n" + (status is null ? row.Summary :
                $"{status.Branch} → {status.Upstream ?? "no upstream"} · {status.Ahead} outgoing · {status.Behind} incoming");
            skip.IsChecked = draft.Skip;
            message.Text = draft.Message;
            working = status?.Files.Where(f => f.IsChanged).ToArray() ?? [];
            files.ItemsSource = working.Select(f => new StageChoice(f.Path, (f.IsStaged ? "Newer edits · " : f.Worktree switch
            {
                '?' => "New · ", 'D' => "Deleted · ", _ => "Modified · "
            }) + f.Path)).ToArray();
            for (int i = 0; i < working.Length; i++)
                if (draft.Selected.Contains(working[i].Path)) files.SelectedItems.Add(files.Items[i]);
            files.Visibility = working.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            loading = false;
            ShowDetails();
            Update();
            if (status is not { Ahead: > 0 } || draft.Outgoing.Length > 0) return;
            draft.Outgoing = "Reading outgoing commits…";
            ShowDetails();
            try
            {
                if (!IsGitEnabled(row.Root)) throw new IOException("Enable Git for this repository again.");
                var repo = await OpenEnabledGitAsync(row.Root);
                draft.Outgoing = await repo.OutgoingCommitsAsync(status);
            }
            catch (Exception error) when (IsFileError(error))
            {
                draft.Outgoing = $"Cannot list outgoing commits. {error.Message}";
            }
            if (!stopped && current == draft) ShowDetails();
        }
        picker.SelectionChanged += async (_, _) =>
        {
            if (picker.SelectedIndex >= 0) await ShowDraftAsync(drafts[picker.SelectedIndex]);
        };
        message.TextChanged += (_, _) =>
        {
            if (loading) return;
            current.Message = message.Text;
            Update();
        };
        skip.Click += (_, _) => { current.Skip = skip.IsChecked == true; Update(); };
        files.SelectionChanged += (_, _) =>
        {
            if (loading) return;
            current.Selected = files.SelectedItems.Cast<StageChoice>().Select(item => item.Path)
                .ToHashSet(StringComparer.Ordinal);
            Update();
        };
        stageAll.Click += (_, _) =>
        {
            if (current.Selected.Count == working.Length) files.SelectedItems.Clear();
            else files.SelectAll();
        };
        pushOnly.Click += (_, _) => { existingOnly = true; dialog.Hide(); };
        await ShowDraftAsync(current);
        if (!CanUseOverview) return null;
        var result = await dialog.ShowAsync();
        if (existingOnly) return [current.Plan(false, true)];
        if (result == ContentDialogResult.None) return null;
        if (!batch) return [current.Plan(current.Row.CommitBlocker is null, result == ContentDialogResult.Primary)];
        return drafts.Select(d => d.Ready ? d.Plan(d.WantsCommit, true) :
            new OverviewSyncPlan(d.Row, GitSyncDirection.Push, d.Reason)).ToArray();
    }
}