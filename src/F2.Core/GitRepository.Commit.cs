namespace F2.Core;

public sealed record GitCommitRequest(string Message, string[] StagePaths, bool Push);

public sealed partial class GitRepository
{
    public async Task<string> OutgoingCommitsAsync(GitStatus status)
    {
        if (status.Ahead == 0 || status.Head is null) return "";
        string log = await InvokeAsync(["log", "-50", "--format=%h %s", $"@{{upstream}}..{status.Head}", "--"]);
        return log.TrimEnd() + (status.Ahead > 50 ? "\nShowing the latest 50 commits." : "");
    }

    public async Task CommitReviewedAsync(GitStatus reviewed, GitCommitRequest request)
    {
        string message = request.Message.Trim();
        if (message.Length == 0 || message.Contains('\0')) throw new IOException("Enter a commit message.");
        if (reviewed.CommitBlocker is { } blocker) throw new IOException(blocker);
        if (request.Push && reviewed.PushCommitBlocker is { } pushBlocker) throw new IOException(pushBlocker);

        bool SameBranch(GitStatus current) => current.Branch == reviewed.Branch &&
            current.Upstream == reviewed.Upstream && current.Head == reviewed.Head &&
            current.Ahead == reviewed.Ahead && current.Behind == reviewed.Behind &&
            current.CommitBlocker is null;

        GitStatus latest = await StatusAsync();
        if (!SameBranch(latest) || !latest.Files.SequenceEqual(reviewed.Files))
            throw new IOException("The branch or files changed since review. Refresh and try again.");

        var selected = request.StagePaths.ToHashSet(StringComparer.Ordinal);
        if (!selected.IsSubsetOf(latest.Files.Where(f => f.IsChanged).Select(f => f.Path)))
            throw new IOException("Select only changes shown in the review.");

        // Never stage unreviewed files with add --all. Keep each invocation below the Windows command line limit.
        var paths = new List<string>();
        int length = 0;
        foreach (string path in selected)
        {
            if (paths.Count > 0 && length + path.Length > 24000)
            {
                await InvokeAsync(["add", "--", .. paths]);
                paths.Clear();
                length = 0;
            }
            paths.Add(path);
            length += path.Length + 3;
        }
        if (paths.Count > 0) await InvokeAsync(["add", "--", .. paths]);

        GitStatus staged = await StatusAsync();
        var retained = reviewed.Files.Where(f => f.IsStaged && !selected.Contains(f.Path));
        var actual = staged.Files.Where(f => f.IsStaged).ToArray();
        if (!SameBranch(staged) || actual.Length == 0 ||
            !actual.Where(f => !selected.Contains(f.Path)).SequenceEqual(retained) ||
            !selected.IsSubsetOf(actual.Select(f => f.Path)))
            throw new IOException("The staged files changed. Review the index before committing.");

        await CommitAsync(message);
        if (!request.Push) return;
        try
        {
            GitStatus committed = await StatusAsync();
            if (committed.Branch != reviewed.Branch || committed.Upstream != reviewed.Upstream ||
                committed.Head is null || committed.Ahead != reviewed.Ahead + 1 || committed.Behind != 0 ||
                (await InvokeAsync(["rev-parse", committed.Head + "^"])).Trim() != reviewed.Head)
                throw new IOException("Branch changed after commit. Review before pushing.");
            await PushAsync(committed);
        }
        catch (IOException error)
        {
            throw new IOException($"Committed locally. Push did not complete. {error.Message}", error);
        }
    }
}