using System.IO.Enumeration;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace F2.Core;

public sealed record BrowserEntry(string Path, string Name, bool IsFolder, bool IsLink, DateTimeOffset ModifiedUtc, long Size);

public sealed record FolderSearchResult(IReadOnlyList<BrowserEntry> Entries, bool Limited, bool SkippedFolders);

public static class FolderReader
{
    public static async IAsyncEnumerable<IReadOnlyList<BrowserEntry>> ReadAsync(
        string path, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken stop = lifetime.Token;
        var batches = Channel.CreateBounded<IReadOnlyList<BrowserEntry>>(2);
        _ = Task.Run(async () =>
        {
            try
            {
                stop.ThrowIfCancellationRequested();
                LocalPaths.RequireOrdinaryPath(path);
                var entries = Enumerate(path);

                var batch = new List<BrowserEntry>(128);
                int batchSize = 32;
                foreach (BrowserEntry entry in entries)
                {
                    stop.ThrowIfCancellationRequested();
                    batch.Add(entry);
                    if (batch.Count == batchSize)
                    {
                        await batches.Writer.WriteAsync(batch, stop).ConfigureAwait(false);
                        batch = new List<BrowserEntry>(128);
                        batchSize = 128;
                    }
                }

                if (batch.Count > 0)
                {
                    await batches.Writer.WriteAsync(batch, stop).ConfigureAwait(false);
                }

                batches.Writer.TryComplete();
            }
            catch (Exception error)
            {
                batches.Writer.TryComplete(error);
            }
        });

        try
        {
            await foreach (var batch in batches.Reader.ReadAllAsync(stop).ConfigureAwait(false))
            {
                stop.ThrowIfCancellationRequested();
                yield return batch;
                stop.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            lifetime.Cancel();
        }
    }

    public static FolderSearchResult Search(string root, string query, int limit, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        token.ThrowIfCancellationRequested();
        LocalPaths.RequireOrdinaryPath(root);
        var matches = new List<BrowserEntry>();
        var folders = new Stack<string>();
        folders.Push(root);
        bool skipped = false;
        while (folders.TryPop(out string? folder))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!LocalPaths.Comparer.Equals(root, folder))
                {
                    LocalPaths.RequireOrdinaryPath(folder);
                }
                foreach (var entry in Enumerate(folder))
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        if (matches.Count == limit)
                        {
                            return new(matches, Limited: true, skipped);
                        }
                        matches.Add(entry);
                    }
                    if (entry.IsFolder && !entry.IsLink && !entry.Name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                    {
                        folders.Push(entry.Path);
                    }
                }
            }
            catch (Exception error) when (!LocalPaths.Comparer.Equals(folder, root) &&
                                            error is IOException or UnauthorizedAccessException)
            {
                skipped = true;
            }
        }
        return new(matches, Limited: false, skipped);
    }

    private static FileSystemEnumerable<BrowserEntry> Enumerate(string path) => new(path,
        (ref FileSystemEntry entry) => new BrowserEntry(
            entry.ToFullPath(), entry.FileName.ToString(), entry.IsDirectory,
            entry.Attributes.HasFlag(FileAttributes.ReparsePoint), entry.LastWriteTimeUtc,
            entry.IsDirectory ? 0 : entry.Length),
        new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false });

    public static string ResolveFolderLink(string path) =>
        new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true) is { } target
            ? LocalPaths.Normalize(target.FullName)
            : throw new IOException("Windows could not resolve this folder link.");
}
