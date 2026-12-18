using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace F2.Core;

public sealed record GitChange(string Path, char Index, char Worktree, bool Conflict = false, string? IndexVersion = null)
{
    public bool IsStaged => !Conflict && Index is not ('.' or '?');
    public bool IsChanged => Conflict || Worktree != '.';
}

public sealed record GitStatus(string Branch, string? Upstream, int Ahead, int Behind, string? Head,
    IReadOnlyList<GitChange> Files, IReadOnlyList<string> Outgoing, IReadOnlyList<string> Incoming, bool IsMerging = false,
    bool IsRebasing = false, string? UpstreamTip = null)
{
    public bool Detached => Branch == "(detached)";
    public bool HasHead => Head is not null;

    public string? CommitBlocker =>
        IsMerging || IsRebasing || Files.Any(f => f.Conflict) ? "Finish the merge, rebase or conflict resolution in Review." :
        Detached ? "Switch to a branch before committing." :
        Files.Count == 0 ? "No changes to commit." : null;

    public string? PushCommitBlocker =>
        Upstream is null || !HasHead ? "A tracked branch with a commit is required to push." :
        Behind > 0 ? "Review incoming commits before pushing." : null;

    public string? SyncSkipReason(GitSyncDirection direction)
    {
        if (IsMerging || IsRebasing || Files.Any(file => file.Conflict))
            return "Finish the current merge, rebase, or conflict resolution first.";
        if (Detached || Upstream is null || !HasHead)
            return "The branch needs a tracked remote and a commit.";
        if (Ahead > 0 && Behind > 0)
            return "The branch has diverged. Review it before syncing.";

        if (direction == GitSyncDirection.Pull)
        {
            if (Files.Count > 0) return "The working tree has local changes.";
            return Ahead > 0 ? "The branch has outgoing commits." : null;
        }
        if (Behind > 0) return "The branch has incoming commits.";
        return Ahead == 0 ? "There are no outgoing commits." : null;
    }
}

public enum GitSyncDirection { Pull, Push }

public enum GitDiffView { Changes, Staged, Outgoing, Incoming }

public sealed record GitImagePair(byte[]? Before, byte[]? After);

public sealed partial class GitRepository
{
    private readonly string git;
    private readonly string gitDirectory;
    public string Root { get; }

    private GitRepository(string git, string root, string gitDirectory) =>
        (this.git, Root, this.gitDirectory) = (git, root, gitDirectory);

    public static string? FindWorkingTreeRoot(string folder)
    {
        LocalPaths.RequireOrdinaryPath(folder);
        for (string? current = folder; current is not null; current = Path.GetDirectoryName(current))
        {
            string marker = Path.Combine(current, ".git");
            if (File.Exists(marker) || Directory.Exists(marker))
            {
                LocalPaths.RequireOrdinaryPath(marker);
                return current;
            }
        }
        return null;
    }

    public static async Task<GitRepository?> FindAsync(string folder, CancellationToken cancellationToken = default)
    {
        string git = FindGit();
        var result = await RunAsync(git, folder, ["rev-parse", "--show-toplevel", "--absolute-git-dir"], cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0 && result.Error.Contains("not a git repository", StringComparison.Ordinal))
        {
            return null;
        }
        string[] paths = result.RequireSuccess().TrimEnd('\r', '\n').Split('\n');
        if (paths.Length != 2)
        {
            throw new IOException("Git did not return the working tree and metadata paths.");
        }
        return new GitRepository(git, Path.GetFullPath(paths[0].TrimEnd('\r')), Path.GetFullPath(paths[1].TrimEnd('\r')));
    }

    public async Task<GitStatus> StatusAsync(CancellationToken cancellationToken = default)
    {
        string output = await InvokeAsync(["status", "--porcelain=v2", "--branch", "--ahead-behind", "--no-renames",
            "--untracked-files=all", "-z"], cancellationToken).ConfigureAwait(false);
        var files = new List<GitChange>();
        string branch = "";
        string? upstream = null;
        int ahead = 0;
        int behind = 0;
        string? head = null;

        foreach (string record in SplitPaths(output))
        {
            if (record.StartsWith("# branch.head ", StringComparison.Ordinal))
            {
                branch = record[14..];
            }
            else if (record.StartsWith("# branch.upstream ", StringComparison.Ordinal))
            {
                upstream = record[18..];
            }
            else if (record.StartsWith("# branch.oid ", StringComparison.Ordinal))
            {
                string oid = record[13..];
                head = oid == "(initial)" ? null : oid;
            }
            else if (record.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                string[] counts = record[12..].Split(' ');
                int.TryParse(counts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out ahead);
                if (counts.Length > 1)
                {
                    int.TryParse(counts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out behind);
                }
                behind = -behind;
            }
            else if (record.StartsWith("? ", StringComparison.Ordinal))
            {
                files.Add(new GitChange(record[2..], '?', '?'));
            }
            else if (record.StartsWith("1 ", StringComparison.Ordinal) || record.StartsWith("u ", StringComparison.Ordinal))
            {
                bool conflict = record[0] == 'u';
                int fields = conflict ? 11 : 9;
                string[] columns = record.Split(' ', fields);
                if (columns.Length == fields && columns[1].Length == 2)
                {
                    string? indexVersion = conflict ? null : $"{columns[4]} {columns[7]}";
                    files.Add(new GitChange(columns[^1], columns[1][0], columns[1][1], conflict, indexVersion));
                }
            }
        }

        Task<string[]> outgoing = ahead > 0 ? ChangesBetweenAsync("@{upstream}...HEAD", cancellationToken) : Task.FromResult(Array.Empty<string>());
        Task<string[]> incoming = behind > 0 ? ChangesBetweenAsync("HEAD...@{upstream}", cancellationToken) : Task.FromResult(Array.Empty<string>());
        Task<string?> upstreamTip = upstream is not null && behind > 0 ? ReadUpstreamTipAsync(cancellationToken)
            : Task.FromResult<string?>(null);
        await Task.WhenAll(outgoing, incoming, upstreamTip).ConfigureAwait(false);
        return new GitStatus(branch, upstream, ahead, behind, head, files, outgoing.Result, incoming.Result,
            File.Exists(Path.Combine(gitDirectory, "MERGE_HEAD")), IsRebaseInProgress(), upstreamTip.Result);
    }

    private async Task<string?> ReadUpstreamTipAsync(CancellationToken token) =>
        (await InvokeAsync(["rev-parse", "--verify", "@{upstream}"], token).ConfigureAwait(false)).Trim();

    private bool IsRebaseInProgress() => Directory.Exists(Path.Combine(gitDirectory, "rebase-merge")) ||
                                        Directory.Exists(Path.Combine(gitDirectory, "rebase-apply"));

    public async Task RebaseIncomingAsync(GitStatus reviewed)
    {
        GitStatus latest = await StatusAsync().ConfigureAwait(false);
        if (latest.Detached || latest.IsMerging || latest.IsRebasing || latest.Files.Count > 0 ||
            latest.Branch != reviewed.Branch || latest.Head != reviewed.Head || latest.Upstream != reviewed.Upstream ||
            latest.UpstreamTip is not { } tip || tip != reviewed.UpstreamTip ||
            latest.Ahead != reviewed.Ahead || latest.Behind != reviewed.Behind || latest.Behind == 0)
        {
            throw new IOException("The branch changed or has working changes. Refresh before rebasing.");
        }
        await RunRebaseAsync(["rebase", "--no-autostash", "--no-update-refs", "--", tip]).ConfigureAwait(false);
    }

    public async Task ContinueRebaseAsync()
    {
        GitStatus status = await StatusAsync().ConfigureAwait(false);
        if (!status.IsRebasing || status.Files.Any(file => file.IsChanged))
        {
            throw new IOException("Stage all conflict resolutions before continuing the rebase.");
        }
        await RunRebaseAsync(["-c", "core.editor=true", "rebase", "--continue"]).ConfigureAwait(false);
    }

    public Task AbortRebaseAsync() => IsRebaseInProgress() ? InvokeAsync(["rebase", "--abort"])
        : throw new IOException("There is no rebase in progress.");

    private async Task RunRebaseAsync(string[] args)
    {
        var result = await RunAsync(git, Root, args, CancellationToken.None).ConfigureAwait(false);
        if (result.ExitCode == 0 || IsRebaseInProgress() &&
            (await StatusAsync().ConfigureAwait(false)).Files.Any(file => file.Conflict))
        {
            return;
        }
        result.RequireSuccess();
    }

    public async Task<string> DiffAsync(string path, GitDiffView view, bool untracked, CancellationToken cancellationToken = default)
    {
        string[] options = ["diff", "--no-ext-diff", "--no-textconv", "--no-color", "--no-renames", "--patch"];
        string[] comparison = view switch
        {
            GitDiffView.Changes when untracked => ["--no-index", "--", "/dev/null", path],
            GitDiffView.Changes => ["--", path],
            GitDiffView.Staged => ["--cached", "--", path],
            GitDiffView.Outgoing => ["@{upstream}...HEAD", "--", path],
            GitDiffView.Incoming => ["HEAD...@{upstream}", "--", path],
            _ => throw new ArgumentOutOfRangeException(nameof(view)),
        };

        bool noIndex = view == GitDiffView.Changes && untracked;
        if (noIndex)
        {
            string fullPath = Path.GetFullPath(path, Root);
            if (LocalPaths.Chain(Root, fullPath).Count < 2 || Directory.Exists(fullPath))
            {
                throw new IOException("The selected path is outside the repository or is no longer a file.");
            }
            LocalPaths.RequireOrdinaryPath(fullPath);
        }

        var result = await RunAsync(git, Root, [.. options, .. comparison], cancellationToken,
            maximumOutput: 48_000).ConfigureAwait(false);
        return noIndex && result.ExitCode == 1 ? result.Output : result.RequireSuccess();
    }

    public async Task<GitImagePair> ImageDiffAsync(string path, GitDiffView view, CancellationToken token)
    {
        const int maxBytes = 12 * 1024 * 1024;
        string fullPath = Path.GetFullPath(path, Root);
        if (LocalPaths.Chain(Root, fullPath).Count < 2)
        {
            throw new IOException("The image is outside the repository.");
        }

        async Task<byte[]?> LoadBlobAsync(string spec)
        {
            var result = await RunAsync(git, Root, ["cat-file", "blob", spec], token,
                maximumBinaryOutput: maxBytes).ConfigureAwait(false);
            if (result.ExitCode != 0 && (result.Error.Contains("does not exist", StringComparison.Ordinal) ||
                result.Error.Contains("exists on disk, but not in", StringComparison.Ordinal) ||
                result.Error.Contains("Not a valid object name", StringComparison.Ordinal)))
            {
                return null;
            }
            result.RequireSuccess();
            return result.BinaryOutput;
        }

        if (view == GitDiffView.Changes)
        {
            byte[]? before = await LoadBlobAsync($":{path}").ConfigureAwait(false);
            if (!File.Exists(fullPath)) return new(before, null);
            LocalPaths.RequireOrdinaryPath(fullPath);
            await using var file = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                4096, FileOptions.Asynchronous);
            return new(before, file.Length <= maxBytes
                ? await ReadImageBytesAsync(file, maxBytes, token).ConfigureAwait(false) : null);
        }
        if (view == GitDiffView.Staged)
        {
            return new(await LoadBlobAsync($"HEAD:{path}").ConfigureAwait(false),
                await LoadBlobAsync($":{path}").ConfigureAwait(false));
        }

        string target = view == GitDiffView.Incoming ? "@{upstream}" : "HEAD";
        string common = (await InvokeAsync(["merge-base", "HEAD", "@{upstream}"], token).ConfigureAwait(false)).Trim();
        return new(await LoadBlobAsync($"{common}:{path}").ConfigureAwait(false),
            await LoadBlobAsync($"{target}:{path}").ConfigureAwait(false));
    }

    private static async Task<byte[]?> ReadImageBytesAsync(Stream stream, int limit, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8192];
        bool exceeded = false;
        int read;
        while ((read = await stream.ReadAsync(chunk.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            if (buffer.Length + read > limit)
            {
                exceeded = true;
            }
            if (!exceeded)
            {
                buffer.Write(chunk, 0, read);
            }
        }
        return exceeded ? null : buffer.ToArray();
    }

    public Task StageAsync(string path) => InvokeAsync(["add", "--", path]);

    public async Task StageResolutionAsync(string path, string? expectedText = null)
    {
        string relative = Path.GetRelativePath(Root, path);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new IOException("The file is outside the repository.");
        }

        if (Directory.Exists(path))
        {
            throw new IOException("The conflict path is a folder. Resolve the path before staging it.");
        }

        relative = relative.Replace(Path.DirectorySeparatorChar, '/');
        string conflicts = await InvokeAsync(["ls-files", "--unmerged", "-z", "--", relative]).ConfigureAwait(false);
        if (conflicts.Length == 0)
        {
            throw new IOException("Git no longer lists this file as conflicted.");
        }
        TextDocument? saved = null;
        if (File.Exists(path))
        {
            try
            {
                saved = await TextDocument.OpenAsync(path).ConfigureAwait(false);
            }
            catch (InvalidDataException) when (expectedText is null)
            {
                // The working version was chosen explicitly for a file the text editor cannot open.
            }
        }
        if (expectedText is not null && !StringComparer.Ordinal.Equals(expectedText, saved?.Text))
        {
            throw new IOException("The saved file changed outside F-2. Reopen it before staging.");
        }
        if (saved is not null && MergeConflicts.Parse(saved.Text).HasMarkers)
        {
            throw new IOException("Remove the remaining conflict markers before staging.");
        }

        await StageAsync(relative).ConfigureAwait(false);
    }

    public async Task StageAllAsync()
    {
        string conflicts = await InvokeAsync(["diff", "--name-only", "--diff-filter=U", "-z", "--"]).ConfigureAwait(false);
        if (conflicts.Length > 0)
        {
            throw new IOException("Resolve and stage conflicted files individually before staging all changes.");
        }

        await InvokeAsync(["add", "--all"]).ConfigureAwait(false);
    }

    public Task UnstageAsync(string path, bool hasHead) => hasHead
        ? InvokeAsync(["restore", "--staged", "--", path])
        : InvokeAsync(["rm", "--cached", "-f", "--", path]);

    public Task CommitAsync(string message) => InvokeAsync(["commit", "-m", message]);

    public async Task FetchAsync(string branch, CancellationToken cancellationToken = default)
    {
        var target = await ReadUpstreamAsync(branch, cancellationToken).ConfigureAwait(false);
        await InvokeAsync(["fetch", "--no-tags", "--no-recurse-submodules", "--", target.Remote], cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> SyncReviewedAsync(GitStatus reviewed, GitSyncDirection direction)
    {
        if (reviewed.SyncSkipReason(direction) is { } reviewedReason) return reviewedReason;
        GitStatus latest = await StatusAsync().ConfigureAwait(false);
        if (latest.SyncSkipReason(direction) is { } reason) return reason;
        if (latest.Branch != reviewed.Branch || latest.Head != reviewed.Head || latest.Upstream != reviewed.Upstream ||
            latest.UpstreamTip != reviewed.UpstreamTip || latest.Ahead != reviewed.Ahead || latest.Behind != reviewed.Behind)
        {
            return "The branch changed since review. Refresh and try again.";
        }

        if (direction == GitSyncDirection.Pull)
        {
            await PullAsync(latest).ConfigureAwait(false);
        }
        else
        {
            await PushAsync(latest).ConfigureAwait(false);
        }
        return null;
    }

    public async Task PullAsync(GitStatus status)
    {
        if (status.IsMerging || status.IsRebasing || status.Files.Count > 0 || status.Ahead > 0)
        {
            throw new IOException("Pull requires a clean working tree and a branch that can fast-forward.");
        }
        var target = await ReadUpstreamAsync(status.Branch).ConfigureAwait(false);
        await InvokeAsync(["pull", "--ff-only", "--no-rebase", "--no-autostash", "--no-recurse-submodules", "--", target.Remote, target.Ref]).ConfigureAwait(false);
    }

    public async Task MergeIncomingAsync(GitStatus reviewed)
    {
        GitStatus latest = await StatusAsync().ConfigureAwait(false);
        if (latest.Detached || latest.IsMerging || latest.IsRebasing || latest.Files.Count > 0 ||
            latest.Branch != reviewed.Branch || latest.Head != reviewed.Head || latest.Upstream != reviewed.Upstream ||
            latest.UpstreamTip is not { } tip || tip != reviewed.UpstreamTip ||
            latest.Ahead != reviewed.Ahead || latest.Behind != reviewed.Behind || latest.Ahead == 0 || latest.Behind == 0)
        {
            throw new IOException("Merge incoming requires a clean, diverged branch. Refresh and review the branch again.");
        }

        var result = await RunAsync(git, Root, ["merge", "--no-commit", "--no-ff", "--no-edit", "--no-autostash",
            "--", tip], CancellationToken.None).ConfigureAwait(false);
        if (result.ExitCode == 1)
        {
            GitStatus merge = await StatusAsync().ConfigureAwait(false);
            if (merge.IsMerging && merge.Files.Any(file => file.Conflict))
            {
                return;
            }
        }
        result.RequireSuccess();
    }

    public async Task PushAsync(GitStatus status)
    {
        GitStatus latest = await StatusAsync().ConfigureAwait(false);
        if (latest.Branch != status.Branch || latest.Head != status.Head || latest.Upstream != status.Upstream ||
            latest.IsMerging || latest.IsRebasing || latest.Files.Any(file => file.Conflict) ||
            latest.Ahead != status.Ahead || latest.Ahead == 0 || latest.Behind > 0 || status.Head is null)
        {
            throw new IOException("The branch changed. Review the outgoing files before pushing again.");
        }

        var target = await ReadUpstreamAsync(status.Branch).ConfigureAwait(false);
        await InvokeAsync(["push", "--no-follow-tags", "--no-recurse-submodules", "--",
            target.Remote, $"{status.Head}:{target.Ref}"]).ConfigureAwait(false);
    }

    private async Task<(string Remote, string Ref)> ReadUpstreamAsync(string branch, CancellationToken cancellationToken = default)
    {
        string current = (await InvokeAsync(["symbolic-ref", "--quiet", "--short", "HEAD"], cancellationToken).ConfigureAwait(false)).TrimEnd('\r', '\n');
        if (!StringComparer.Ordinal.Equals(current, branch))
        {
            throw new IOException("The current branch changed. Refresh Git and try again.");
        }
        string output = await InvokeAsync(["for-each-ref", "--format=%(upstream:remotename)%00%(upstream:remoteref)",
            "--count=1", "--", $"refs/heads/{branch}"], cancellationToken).ConfigureAwait(false);
        string[] target = output.TrimEnd('\r', '\n').Split('\0');
        if (target.Length != 2 || string.IsNullOrWhiteSpace(target[0]) || !target[1].StartsWith("refs/heads/", StringComparison.Ordinal))
        {
            throw new IOException("This branch has no tracked remote branch.");
        }
        return (target[0], target[1]);
    }

    private async Task<string[]> ChangesBetweenAsync(string range, CancellationToken token) =>
        SplitPaths(await InvokeAsync(["diff", "--name-only", "--no-renames", "-z", range, "--"], token).ConfigureAwait(false));

    private static string[] SplitPaths(string output) => output.Split('\0', StringSplitOptions.RemoveEmptyEntries);

    private async Task<string> InvokeAsync(string[] arguments, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(git, Root, arguments, cancellationToken).ConfigureAwait(false);
        return result.RequireSuccess();
    }

    private static string FindGit()
    {
        string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd", "git.exe");
        if (File.Exists(installed))
        {
            return installed;
        }
        foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string directory = entry.Trim('"');
            if (Path.IsPathFullyQualified(directory))
            {
                string candidate = Path.Combine(directory, "git.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }
        throw new IOException("Git for Windows was not found.");
    }

    private static async Task<GitResult> RunAsync(string git, string folder, string[] arguments, CancellationToken cancellationToken,
        int? maximumOutput = null, int? maximumBinaryOutput = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(git)
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string name in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_COMMON_DIR", "GIT_NAMESPACE" })
        {
            start.Environment.Remove(name);
        }
        start.Environment["LC_ALL"] = "C";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.ArgumentList.Add("--literal-pathspecs");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("core.fsmonitor=false");
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            using Process process = Process.Start(start) ?? throw new IOException("Git could not start.");
            var binary = maximumBinaryOutput is { } bytes
                ? ReadImageBytesAsync(process.StandardOutput.BaseStream, bytes, timeout.Token)
                : Task.FromResult<byte[]?>(null);
            var output = maximumBinaryOutput is not null ? Task.FromResult("") : maximumOutput is { } limit
                ? ReadPreviewAsync(process.StandardOutput, limit, timeout.Token)
                : process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                return new GitResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false),
                    await binary.ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch (Exception failure) when (failure is InvalidOperationException or Win32Exception) { }
                }
                cancellationToken.ThrowIfCancellationRequested();
                throw new IOException("Git did not finish within 90 seconds.");
            }
        }
        catch (Win32Exception error)
        {
            throw new IOException($"Could not run Git. {error.Message}", error);
        }
    }

    private static async Task<string> ReadPreviewAsync(StreamReader reader, int limit, CancellationToken token)
    {
        char[] buffer = new char[4096];
        var preview = new StringBuilder();
        bool truncated = false;
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            int keep = Math.Min(read, limit - preview.Length);
            preview.Append(buffer, 0, keep);
            truncated |= keep < read;
        }
        if (truncated)
        {
            if (char.IsHighSurrogate(preview[^1]))
            {
                preview.Length--;
            }
            preview.Append("\n\n[Diff preview truncated]");
        }
        return preview.ToString();
    }

    private sealed record GitResult(int ExitCode, string Output, string Error, byte[]? BinaryOutput)
    {
        public string RequireSuccess()
        {
            if (ExitCode == 0)
            {
                return Output;
            }
            string message = Error.Trim();
            if (message.Contains("detected dubious ownership", StringComparison.Ordinal))
            {
                throw new IOException("Git blocked this repository because it is owned by a different account.");
            }
            if (message.Length == 0)
            {
                message = Output.Trim();
            }
            throw new IOException(message.Length > 1600 ? message[..1600] + "…" :
                message.Length == 0 ? $"Git exited with code {ExitCode}." : message);
        }
    }
}
