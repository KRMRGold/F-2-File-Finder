namespace F2.Core;

public sealed record GitDiscoveryResult(IReadOnlyList<string> Roots, bool Incomplete);

public enum GitLocationState { Present, Missing, Unavailable }

public static class GitRepositoryDiscovery
{
    public static GitLocationState Inspect(string root)
    {
        try
        {
            string path = LocalPaths.Normalize(root);
            var drive = new DriveInfo(Path.GetPathRoot(path)!);
            if (!drive.IsReady) return GitLocationState.Unavailable;
            try
            {
                LocalPaths.RequireOrdinaryPath(Path.Combine(path, ".git"));
                return GitLocationState.Present;
            }
            catch (Exception error) when (error is DirectoryNotFoundException or FileNotFoundException)
            {
                return drive.IsReady ? GitLocationState.Missing : GitLocationState.Unavailable;
            }
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            return GitLocationState.Unavailable;
        }
    }

    public static GitDiscoveryResult Scan(IEnumerable<string> folders, CancellationToken token = default,
        int directoryLimit = 15_000)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(directoryLimit);
        var roots = new HashSet<string>(LocalPaths.Comparer);
        var visited = new HashSet<string>(LocalPaths.Comparer);
        var pending = new Queue<string>();
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
        };
        bool incomplete = false;

        bool QueueFolder(string folder)
        {
            if (visited.Contains(folder)) return true;
            if (visited.Count >= directoryLimit)
            {
                incomplete = true;
                return false;
            }
            visited.Add(folder);
            pending.Enqueue(folder);
            return true;
        }

        foreach (string folder in folders)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                string path = LocalPaths.Normalize(folder);
                LocalPaths.RequireOrdinaryPath(path);
                if (!QueueFolder(path)) break;
            }
            catch (Exception error) when (IsUnavailable(error))
            {
                incomplete = true;
            }
        }

        while (pending.TryDequeue(out string? folder))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                string marker = Path.Combine(folder, ".git");
                if ((File.Exists(marker) || Directory.Exists(marker)) &&
                    !File.GetAttributes(marker).HasFlag(FileAttributes.ReparsePoint))
                {
                    roots.Add(folder);
                }

                foreach (string child in Directory.EnumerateDirectories(folder, "*", options))
                {
                    token.ThrowIfCancellationRequested();
                    if (!LocalPaths.Comparer.Equals(Path.GetFileName(child), ".git") && !QueueFolder(child))
                    {
                        break;
                    }
                }
            }
            catch (Exception error) when (IsUnavailable(error))
            {
                incomplete = true;
            }
        }
        return new GitDiscoveryResult(roots.ToArray(), incomplete);
    }

    private static bool IsUnavailable(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
