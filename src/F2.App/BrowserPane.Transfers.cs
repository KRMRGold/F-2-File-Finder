using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;

namespace F2.App;

public sealed partial class BrowserPane
{
    private FileClipboard? fileClipboard;
    public bool IsTransferring { get; private set; }
    internal Func<bool>? IsEditorBusy { get; set; }
    internal event Action<string, string>? ItemMoved;

    private void StageSelection(FileTransferKind kind)
    {
        if (IsTransferring || navigation.Active is not { } active || !panes.TryGetValue(active, out var column))
        {
            return;
        }

        BrowserEntry[] entries = SelectedEntries(column);
        if (entries.Length == 0 || entries.Any(entry => entry.IsLink))
        {
            return;
        }

        try
        {
            string[] sources = entries.Select(entry => entry.Path).ToArray();
            uint sequence = WindowsFileClipboard.Write(ShellOwner, sources, kind);
            fileClipboard = new FileClipboard(kind, sources, sequence);
            notice = ClipboardHint;
            Render();
        }
        catch (IOException error)
        {
            ShowNotice(error.Message);
        }
    }

    internal void RefreshClipboard()
    {
        if (fileClipboard is { } clipboard && clipboard.Sequence != WindowsFileClipboard.Sequence)
        {
            fileClipboard = null;
            ScheduleRender(immediate: true);
        }
    }

    private string? ClipboardHint
    {
        get
        {
            if (fileClipboard is not { } clipboard)
            {
                return null;
            }
            string action = clipboard.Kind == FileTransferKind.Move ? "Cut" : "Copied";
            string items = clipboard.Sources.Length == 1 ? $"“{Path.GetFileName(clipboard.Sources[0])}”"
                : $"{clipboard.Sources.Length:N0} items";
            return $"{action} {items} to the clipboard.";
        }
    }

    private async Task PasteAsync(string folder)
    {
        try
        {
            if (WindowsFileClipboard.Read(ShellOwner) is { } contents)
            {
                await TransferAsync(contents.Sources, folder, contents.Kind, contents.Sequence);
            }
        }
        catch (IOException error)
        {
            ShowNotice(error.Message);
        }
    }

    private async void FileKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Handled || updating || IsTransferring || IsGitInput(args.OriginalSource) || IsRecycleInput(args.OriginalSource) ||
            IsWithin(args.OriginalSource, TerminalPanel) || IsWithin(args.OriginalSource, PreviewText))
        {
            return;
        }
        if (args.Key == VirtualKey.F && ModifierDown(VirtualKey.Control) && !ModifierDown(VirtualKey.Shift))
        {
            args.Handled = true;
            OpenSearch();
            return;
        }
        if (PathBox.FocusState != FocusState.Unfocused || SearchBox.FocusState != FocusState.Unfocused)
        {
            return;
        }
        if (args.Key == VirtualKey.Escape)
        {
            if (fileDrag is not null || columnDrag is not null)
            {
                FinishDrag();
                FinishColumnDrag();
                args.Handled = true;
            }
            else if (searchColumn is not null)
            {
                CloseSearch(focusColumn: true);
                args.Handled = true;
            }
            else if (fileClipboard is { Kind: FileTransferKind.Move } clipboard)
            {
                UpdateClipboard(clipboard, []);
                notice = null;
                Render();
                args.Handled = true;
            }
            return;
        }
        // Alt+Left/Right walks the active viewer tab's file history.
        // Text page, terminal, Git and path/search inputs returned
        // above, so their Alt+arrow word jumps are untouched; column
        // folder expand/collapse ignores Alt for the same reason.
        if (args.Key is VirtualKey.Left or VirtualKey.Right &&
            ModifierDown(VirtualKey.Menu) && !ModifierDown(VirtualKey.Control))
        {
            NavigateViewerHistory(args.Key == VirtualKey.Left ? -1 : 1);
            args.Handled = true;
            return;
        }
        if (navigation.Active is not { } active || !panes.TryGetValue(active, out var column) ||
            ModifierDown(VirtualKey.Menu))
        {
            return;
        }

        bool shift = ModifierDown(VirtualKey.Shift);
        if (ModifierDown(VirtualKey.Control))
        {
            if (shift)
            {
                if (args.Key == VirtualKey.N && !args.KeyStatus.WasKeyDown)
                {
                    args.Handled = true;
                    await NewFolderAsync(active.Path);
                }
                return;
            }
            switch (args.Key)
            {
                case VirtualKey.C:
                    args.Handled = true;
                    StageSelection(FileTransferKind.Copy);
                    break;
                case VirtualKey.X:
                    args.Handled = true;
                    StageSelection(FileTransferKind.Move);
                    break;
                case VirtualKey.V when !args.KeyStatus.WasKeyDown:
                    args.Handled = true;
                    await PasteAsync(active.Path);
                    break;
                case VirtualKey.Y when !args.KeyStatus.WasKeyDown:
                    args.Handled = true;
                    await UndoAsync(true);
                    break;
                case VirtualKey.Z when !args.KeyStatus.WasKeyDown:
                    args.Handled = true;
                    await UndoAsync();
                    break;
            }
        }
        else if (!shift && !args.KeyStatus.WasKeyDown)
        {
            if (args.Key == VirtualKey.Delete)
            {
                args.Handled = true;
                await DeleteAsync(SelectedEntries(column));
            }
            else if (args.Key == VirtualKey.F2 && SelectedEntries(column) is [var entry])
            {
                args.Handled = true;
                await RenameAsync(entry);
            }
        }
    }

    private async Task TransferAsync(string[] sources, string folder, FileTransferKind kind, uint? clipboardSequence = null)
    {
        if (stopped || IsTransferring || navigationRequests.Count > 0 || sources.Length == 0)
        {
            return;
        }

        bool move = kind == FileTransferKind.Move;
        if (move && IsEditorBusy?.Invoke() == true)
        {
            ShowNotice("Wait for the editor to finish, then try the move again.");
            return;
        }

        IsTransferring = true;
        ShowNotice(move ? "Moving…" : "Copying…", progress: true);
        try
        {
            FileTransferResult result;
            try
            {
                result = await Task.Run(() => FileTransfers.IntoFolder(sources, folder, kind));
            }
            catch (FileNameConflictException conflict)
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot, Title = "Item already exists",
                    Content = $"“{conflict.ItemName}” is already in the destination. Keep both to give the incoming item a different name.",
                    PrimaryButtonText = "Keep both", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                {
                    notice = null;
                    return;
                }
                result = await Task.Run(() => FileTransfers.IntoFolder(sources, folder, kind, keepBoth: true));
            }

            if (move)
            {
                if (clipboardSequence is { } sequence && result.Completed.Count > 0)
                {
                    string[] remaining = sources.Where(source => !result.Completed.Any(item =>
                        ContainsPath(item.Source, source))).ToArray();
                    UpdateClipboard(new FileClipboard(kind, sources, sequence), remaining);
                }
                foreach (TransferredItem item in result.Completed)
                {
                    ApplyMovedItem(item.Source, item.Destination, consumeCut: true);
                }
                await RecordMovesAsync("Move", result.Completed);
            }
            else
            {
                await RecordCreatedFilesAsync("Copy", result.Completed.Select(item => item.Destination).ToArray());
            }
            InvalidateChangedListings(move ? result.CompletedSources : [], folder);
            UpdateAddress();

            int count = result.Completed.Count;
            string verb = move ? "Moved" : "Copied";
            string summary = count == 0 ? $"No items {verb.ToLowerInvariant()}."
                : $"{verb} {count:N0} {(count == 1 ? "item" : "items")}.";
            SetNotice(result.Error is null ? summary : $"{summary} {result.Error}", actionable: result.Error is not null);
        }
        catch (Exception error) when (IsFileError(error))
        {
            notice = error.Message;
        }
        finally
        {
            IsTransferring = false;
            Render();
        }
    }

    private void ApplyMovedItem(string path, string destination, bool consumeCut)
    {
        navigation.ApplyMove(path, destination);
        // Dirty inline buffers follow the file, like editor tabs do.
        foreach (TextDocument buffer in inlineBuffers.Values.ToArray())
        {
            string moved = LocalPaths.RebaseMovedPath(buffer.Path, path, destination);
            if (!LocalPaths.Comparer.Equals(moved, buffer.Path))
            {
                inlineBuffers.Remove(buffer.Path);
                buffer.MoveTo(moved);
                inlineBuffers[moved] = buffer;
            }
        }
        // Viewer tabs and remembered text positions follow the file.
        bool viewerMoved = false;
        EnsureViewerTabHistories();
        foreach (ViewerTabHistory history in viewerTabHistories)
        {
            history.Rebase(path, destination);
        }
        for (int i = 0; i < viewerTabs.Count; i++)
        {
            if (viewerTabs[i] is not { } tab)
            {
                continue; // Empty + tab: nothing to rebase.
            }
            string moved = LocalPaths.RebaseMovedPath(tab, path, destination);
            if (!LocalPaths.Comparer.Equals(moved, tab))
            {
                viewerTabs[i] = moved;
                // The tab's media session follows it, still playing.
                EnsureViewerMediaSessions();
                if (viewerMediaSessions[i] is { } session)
                {
                    session.Path = moved;
                }
                viewerMoved = true;
            }
        }
        string? Rebase(string? candidate) => candidate is null
            ? null : LocalPaths.RebaseMovedPath(candidate, path, destination);
        previewDismissedPath = Rebase(previewDismissedPath);
        lastSelectedPreviewPath = Rebase(lastSelectedPreviewPath);
        textPositionPath = Rebase(textPositionPath);
        string? movedPreview = Rebase(previewPath);
        if (!LocalPaths.Comparer.Equals(movedPreview, previewPath))
        {
            previewPath = movedPreview;
            viewerMoved = true;
        }
        if (viewerPositions.Any(position =>
                !LocalPaths.Comparer.Equals(
                    LocalPaths.RebaseMovedPath(position.Path, path, destination), position.Path)))
        {
            viewerPositions = viewerPositions.Select(position => position with
            {
                Path = LocalPaths.RebaseMovedPath(position.Path, path, destination),
            }).ToArray();
            SaveViewerPositions();
        }
        if (viewerMoved)
        {
            SaveViewerTabs();
            RefreshViewerTabs();
        }
        ItemMoved?.Invoke(path, destination);
        if (fileClipboard is { } clipboard && clipboard.Sources.Any(source => ContainsPath(path, source)))
        {
            string[] remaining = consumeCut && clipboard.Kind == FileTransferKind.Move
                ? clipboard.Sources.Where(source => !ContainsPath(path, source)).ToArray()
                : clipboard.Sources.Select(source => LocalPaths.RebaseMovedPath(source, path, destination)).ToArray();
            UpdateClipboard(clipboard, remaining);
        }
        foreach (string selected in navigation.Selected.Append(navigation.FocusedItem).OfType<string>().ToArray())
        {
            if (ContainsPath(path, selected))
            {
                navigation.ForgetEntry(selected);
            }
        }
    }

    private void ApplyRemovedItem(string path)
    {
        navigation.ApplyRemoval(path);
        if (fileClipboard is { } clipboard && clipboard.Sources.Any(source => ContainsPath(path, source)))
        {
            UpdateClipboard(clipboard, clipboard.Sources.Where(source => !ContainsPath(path, source)).ToArray());
        }
    }

    private void InvalidateChangedListings(IReadOnlyList<string> sources, string? destination = null)
    {
        RefreshAfterFileChange();
        foreach (string path in listings.Keys.Where(path => LocalPaths.Comparer.Equals(path, destination) ||
                     sources.Any(source => LocalPaths.Comparer.Equals(Path.GetDirectoryName(source), path) ||
                                          ContainsPath(source, path))).ToArray())
        {
            InvalidateListing(path);
        }
    }

    private void UpdateClipboard(FileClipboard clipboard, string[] sources)
    {
        try
        {
            uint sequence = WindowsFileClipboard.Write(ShellOwner, sources, clipboard.Kind, clipboard.Sequence);
            fileClipboard = sources.Length > 0 && sequence != 0 ? clipboard with { Sources = sources, Sequence = sequence } : null;
        }
        catch (IOException)
        {
            fileClipboard = null;
        }
    }

    private static bool ContainsPath(string ancestor, string candidate) => LocalPaths.Chain(ancestor, candidate).Count > 0;

    private sealed record FileClipboard(FileTransferKind Kind, string[] Sources, uint Sequence);
}
