using F2.Core;

namespace F2.App;

public sealed partial class BrowserPane
{
    private readonly Stack<UndoStep> undo = new();

    private async Task RecordMovesAsync(string action, IReadOnlyList<TransferredItem> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        UndoItem[] reversals = await Task.Run(() => items.Reverse().Select(item =>
            new UndoItem(item.Destination, item.Source, ReadUndoIdentity(item.Destination))).ToArray());
        undo.Push(new UndoStep(action, new Queue<UndoItem>(reversals)));
    }

    private async Task RecordCreatedFilesAsync(string action, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        UndoItem[] reversals = await Task.Run(() => paths.Reverse().Select(path =>
        {
            try
            {
                return new UndoItem(path, Copy: new CopiedItemState(path));
            }
            catch (Exception error) when (IsFileError(error))
            {
                return new UndoItem(path);
            }
        }).ToArray());
        undo.Push(new UndoStep(action, new Queue<UndoItem>(reversals)));
    }

    private static LocalFileIdentity? ReadUndoIdentity(string path)
    {
        try { return LocalFileIdentity.Read(path); }
        catch (Exception error) when (IsFileError(error)) { return null; }
    }

    private async Task UndoAsync()
    {
        if (IsTransferring || navigationRequests.Count > 0 || IsEditorBusy?.Invoke() == true ||
            !undo.TryPeek(out UndoStep? step))
        {
            return;
        }

        IsTransferring = true;
        ShowNotice($"Undoing {step.Action.ToLowerInvariant()}…");
        try
        {
            while (step.Items.TryPeek(out UndoItem? item))
            {
                if (item.Recycled is { } deleted)
                {
                    await RecycleBin.RestoreAsync(deleted, ShellOwner);
                    InvalidateChangedListings([], Path.GetDirectoryName(deleted.OriginalPath));
                }
                else if (item.Copy is { } copy)
                {
                    if (HasOpenDocuments?.Invoke([item.Path]) == true)
                    {
                        throw new IOException("Close the affected editor tabs before undoing this action.");
                    }
                    await Task.Run(() => copy.RequireUnchanged(item.Path));
                    RecycleResult removed = await RecycleBin.SendAsync([item.Path], ShellOwner);
                    if (removed.Completed.Count == 0)
                    {
                        throw new IOException(removed.Error ?? "Windows could not recycle the item.");
                    }
                    ApplyRemovedItem(item.Path);
                    InvalidateChangedListings([item.Path]);
                }
                else if (item.Identity is not { } identity)
                {
                    throw new IOException("Windows could not identify the item when it was changed.");
                }
                else if (item.Original is { } original)
                {
                    await Task.Run(() => FileEdits.UndoMove(item.Path, original, identity));
                    ApplyMovedItem(item.Path, original, consumeCut: false);
                    InvalidateChangedListings([item.Path], Path.GetDirectoryName(original));
                }
                else
                {
                    await Task.Run(() => FileEdits.UndoNewFolder(item.Path, identity));
                    ApplyRemovedItem(item.Path);
                    InvalidateChangedListings([item.Path]);
                }
                step.Items.Dequeue();
                UpdateAddress();
            }
            undo.Pop();
            notice = $"Undid {step.Action.ToLowerInvariant()}.";
            FocusActiveColumnIfNeeded();
        }
        catch (Exception error) when (IsFileError(error))
        {
            notice = $"Could not undo {step.Action.ToLowerInvariant()}. {error.Message}";
        }
        finally
        {
            IsTransferring = false;
            Render();
        }
        await ReadRecycleColumnAsync();
    }

    private void ForgetRecycledUndoEntries(HashSet<string> removedPaths)
    {
        var remaining = undo.Reverse().Select(step =>
            new UndoStep(step.Action, new Queue<UndoItem>(step.Items.Where(item =>
                item.Recycled?.RecyclePath is not { } path || !removedPaths.Contains(path)))))
            .Where(step => step.Items.Count > 0).ToArray();
        undo.Clear();
        foreach (UndoStep step in remaining) undo.Push(step);
    }

    private sealed record UndoStep(string Action, Queue<UndoItem> Items);
    private sealed record UndoItem(string Path, string? Original = null,
        LocalFileIdentity? Identity = null, RecycledItem? Recycled = null, CopiedItemState? Copy = null);
}
