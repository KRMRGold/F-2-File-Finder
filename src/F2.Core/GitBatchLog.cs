namespace F2.Core;

public enum GitBatchState { Succeeded, Skipped, Failed }

public sealed record GitBatchResult(string Root, GitBatchState State, string Message);

public sealed record GitBatchReport(string Action, DateTime Finished, IReadOnlyList<GitBatchResult> Results)
{
    public string Summary => $"{Action} finished. {Results.Count(r => r.State == GitBatchState.Succeeded):N0} succeeded, " +
        $"{Results.Count(r => r.State == GitBatchState.Skipped):N0} skipped, " +
        $"{Results.Count(r => r.State == GitBatchState.Failed):N0} failed.";

    public string Describe(bool issuesOnly)
    {
        var entries = Results.Where(r => !issuesOnly || r.State != GitBatchState.Succeeded)
            .OrderByDescending(r => r.State).ThenBy(r => r.Root, LocalPaths.Comparer)
            .Select(r => $"{r.State} · {Path.GetFileName(r.Root)}\n{r.Message}\n{r.Root}");
        string details = string.Join("\n\n", entries);
        return Summary + "\n\n" + (details.Length == 0 ? "No skips or failures." : details);
    }
}

public sealed class GitBatchLog
{
    private readonly List<GitBatchReport> reports = [];
    public IReadOnlyList<GitBatchReport> Reports => reports;

    public void Add(string action, IEnumerable<GitBatchResult> results)
    {
        reports.Insert(0, new GitBatchReport(action, DateTime.Now, results.ToArray()));
        if (reports.Count > 10) reports.RemoveAt(10);
    }
}
