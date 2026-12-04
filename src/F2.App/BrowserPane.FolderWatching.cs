using F2.Core;
using Microsoft.UI.Dispatching;

namespace F2.App;

public sealed partial class BrowserPane
{
    private readonly DispatcherQueueTimer watchTimer;
    private readonly Dictionary<string, FileSystemWatcher> folderWatches = new(LocalPaths.Comparer);
    private readonly Dictionary<string, FolderListing> refreshingListings = new(LocalPaths.Comparer);
    private readonly HashSet<string> changedFolders = new(LocalPaths.Comparer);
    private bool searchNeedsRefresh;

    private void WatchFolders(HashSet<string> needed)
    {
        foreach (string path in folderWatches.Keys.Where(path => !needed.Contains(path)).ToArray())
        {
            folderWatches.Remove(path, out var watcher);
            watcher!.Dispose();
            changedFolders.Remove(path);
        }
        foreach (string path in needed)
        {
            bool recursive = searchSummary is not null && LocalPaths.Comparer.Equals(path, searchRoot);
            if (!folderWatches.TryGetValue(path, out var watcher))
            {
                if (listings[path].Error is not null)
                {
                    continue;
                }

                try
                {
                    watcher = new FileSystemWatcher(path)
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                                       NotifyFilters.LastWrite | NotifyFilters.Size,
                        IncludeSubdirectories = recursive,
                    };
                    var source = watcher;
                    watcher.Changed += (_, args) => QueueFolderChange(path, source, args.FullPath);
                    watcher.Created += (_, args) => QueueFolderChange(path, source, args.FullPath);
                    watcher.Deleted += (_, args) => QueueFolderChange(path, source, args.FullPath);
                    watcher.Renamed += (_, args) => QueueFolderChange(path, source, args.FullPath);
                    watcher.Error += (_, _) => QueueFolderChange(path, source, null);
                    watcher.EnableRaisingEvents = true;
                    folderWatches.Add(path, watcher);
                }
                catch (Exception error) when (IsFileError(error))
                {
                    watcher?.Dispose();
                }
            }
            else if (watcher.IncludeSubdirectories != recursive)
            {
                try
                {
                    watcher.IncludeSubdirectories = recursive;
                }
                catch (Exception error) when (IsFileError(error))
                {
                    folderWatches.Remove(path);
                    watcher.Dispose();
                }
            }
        }
    }

    private void QueueFolderChange(string folder, FileSystemWatcher source, string? changedPath)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (stopped || folderWatches.GetValueOrDefault(folder) != source)
            {
                return;
            }

            bool direct = changedPath is null || LocalPaths.Comparer.Equals(Path.GetDirectoryName(changedPath), folder);
            if (direct)
            {
                changedFolders.Add(folder);
            }
            if (searchSummary is not null && searchRoot is { } root && LocalPaths.Chain(root, folder).Count > 0 &&
                (changedPath is null || !Path.GetRelativePath(root, changedPath).Split(Path.DirectorySeparatorChar)
                    .Contains(".git", StringComparer.OrdinalIgnoreCase)))
            {
                searchNeedsRefresh = true;
            }
            if (!watchTimer.IsRunning && (changedFolders.Count > 0 || searchNeedsRefresh))
            {
                watchTimer.Start();
            }
        });
    }

    private void RefreshChangedFolders()
    {
        if (IsTransferring || navigationRequests.Count > 0)
        {
            watchTimer.Start();
            return;
        }
        bool refreshGit = false;
        foreach (string path in changedFolders.ToArray())
        {
            if (refreshingListings.ContainsKey(path) || listings.GetValueOrDefault(path)?.IsLoading == true)
            {
                continue;
            }
            changedFolders.Remove(path);
            if (listings.ContainsKey(path))
            {
                RefreshListing(path);
                refreshGit = true;
            }
        }
        if (searchNeedsRefresh && searchWork is null)
        {
            searchNeedsRefresh = false;
            _ = SearchAsync(clearResults: false);
        }
        if (refreshGit)
        {
            MarkGitChanged();
        }
        if (changedFolders.Count > 0 || searchNeedsRefresh)
        {
            watchTimer.Start();
        }
    }

    private void RefreshListing(string path)
    {
        void Publish(FolderListing updated, bool _)
        {
            if (stopped || updated.IsLoading || refreshingListings.GetValueOrDefault(path) != updated)
            {
                return;
            }

            refreshingListings.Remove(path);
            listings[path].Dispose();
            listings[path] = updated;
            if (updated.Error is null)
            {
                ReconcileSelection(path, updated.Entries);
            }
            ScheduleRender(immediate: true);
        }
        var replacement = new FolderListing(path, Publish);
        refreshingListings.Add(path, replacement);
        if (!replacement.IsLoading)
        {
            Publish(replacement, true);
        }
    }

    private void StopFolderWatching()
    {
        watchTimer.Stop();
        foreach (var watcher in folderWatches.Values)
        {
            watcher.Dispose();
        }
        folderWatches.Clear();
        foreach (var listing in refreshingListings.Values)
        {
            listing.Dispose();
        }
        refreshingListings.Clear();
    }
}
