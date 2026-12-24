using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using F2.Core;

namespace F2.App;

public sealed partial class BrowserPane
{
    private readonly Stack<UndoStep> undo = new();

    private readonly Stack<UndoStep> redo = new();

    private void RecordStep(UndoStep step)
    {
        redo.Clear();
        undo.Push(step);
    }

    private async void UndoClicked(object sender, RoutedEventArgs args) => await UndoAsync();
    private async void RedoClicked(object sender, RoutedEventArgs args) => await UndoAsync(true);

    private void UpdateHistoryButton(Button button, Stack<UndoStep> history, string label, string shortcut)
    {
        button.IsEnabled = history.Count > 0 && !IsTransferring && navigationRequests.Count == 0;
        string action = history.TryPeek(out var step) ? " " + step.Action.ToLowerInvariant() : "";
        ToolTipService.SetToolTip(button, $"{label}{action} ({shortcut})");
    }

    private async Task RecordMovesAsync(string action, IReadOnlyList<TransferredItem> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        UndoItem[] reversals = await Task.Run(() => items.Reverse().Select(item =>
            new UndoItem(item.Destination, item.Source, ReadUndoIdentity(item.Destination))).ToArray());
        RecordStep(new UndoStep(action, new Queue<UndoItem>(reversals)));
    }

    private async Task RecordCreatedFilesAsync(string action, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        UndoItem[] reversals = await Task.Run(() => paths.Reverse().Select(CaptureCreated).ToArray());
        RecordStep(new UndoStep(action, new Queue<UndoItem>(reversals)));
    }

    private static UndoItem CaptureCreated(string path)
    {
        try { return new UndoItem(path, Copy: new CopiedItemState(path)); }
        catch (Exception error) when (IsFileError(error)) { return new UndoItem(path); }
    }

    private static LocalFileIdentity? ReadUndoIdentity(string path)
    {
        try { return LocalFileIdentity.Read(path); }
        catch (Exception error) when (IsFileError(error)) { return null; }
    }

    private async Task UndoAsync(bool redoing = false)
    {
        var history = redoing ? redo : undo;
        var opposite = redoing ? undo : redo;
        var inverse = new Stack<UndoItem>();
        string verb = redoing ? "redo" : "undo";
        if (IsTransferring || navigationRequests.Count > 0 || IsEditorBusy?.Invoke() == true ||
            !history.TryPeek(out UndoStep? step))
        {
            return;
        }

        IsTransferring = true;
        ShowNotice($"{(redoing ? "Redoing" : "Undoing")} {step.Action.ToLowerInvariant()}…", progress: true);
        try
        {
            while (step.Items.TryPeek(out UndoItem? item))
            {
                if (item.Recycled is { } deleted)
                {
                    await RecycleBin.RestoreAsync(deleted, ShellOwner);
                    inverse.Push(await Task.Run(() => CaptureCreated(deleted.OriginalPath)));
                    InvalidateChangedListings([], Path.GetDirectoryName(deleted.OriginalPath));
                }
                else if (item.Copy is { } copy)
                {
                    if (HasOpenDocuments?.Invoke([item.Path]) == true)
                    {
                        throw new IOException("Save or discard unsaved edits in the affected files before changing this item.");
                    }
                    await Task.Run(() => copy.RequireUnchanged(item.Path));
                    RecycleResult removed = await RecycleBin.SendAsync([item.Path], ShellOwner);
                    if (removed.Completed.Count == 0)
                    {
                        throw new IOException(removed.Error ?? "Windows could not recycle the item.");
                    }
                    if (removed.Completed[0] is { RecyclePath: not null } recycled)
                        inverse.Push(new UndoItem(item.Path, Recycled: recycled));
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
                    inverse.Push(new UndoItem(original, item.Path, identity));
                    ApplyMovedItem(item.Path, original, consumeCut: false);
                    InvalidateChangedListings([item.Path], Path.GetDirectoryName(original));
                }
                step.Items.Dequeue();
                UpdateAddress();
            }
            history.Pop();
            notice = $"{(redoing ? "Redid" : "Undid")} {step.Action.ToLowerInvariant()}.";
            FocusActiveColumnIfNeeded();
        }
        catch (Exception error) when (IsFileError(error) || error is System.Runtime.InteropServices.COMException)
        {
            SetNotice($"Could not {verb} {step.Action.ToLowerInvariant()}. {error.Message}", actionable: true);
        }
        finally
        {
            // Keep successful reversals available even if a later item was blocked.
            if (inverse.Count > 0) opposite.Push(new UndoStep(step.Action, new Queue<UndoItem>(inverse)));
            IsTransferring = false;
            Render();
        }
        await ReadRecycleColumnAsync();
    }

    private void ForgetRecycledUndoEntries(HashSet<string> removedPaths)
    {
        Prune(undo, removedPaths);
        Prune(redo, removedPaths);
    }

    private static void Prune(Stack<UndoStep> history, HashSet<string> removedPaths)
    {
        var remaining = history.Reverse().Select(step =>
            new UndoStep(step.Action, new Queue<UndoItem>(step.Items.Where(item =>
                item.Recycled?.RecyclePath is not { } path || !removedPaths.Contains(path)))))
            .Where(step => step.Items.Count > 0).ToArray();
        history.Clear();
        foreach (UndoStep step in remaining) history.Push(step);
    }

    private sealed record UndoStep(string Action, Queue<UndoItem> Items);
    private sealed record UndoItem(string Path, string? Original = null,
        LocalFileIdentity? Identity = null, RecycledItem? Recycled = null, CopiedItemState? Copy = null);
}
