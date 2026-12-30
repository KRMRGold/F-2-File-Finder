using System.Runtime.InteropServices;
using F2.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace F2.App;

public sealed partial class BrowserPane
{
    private Task<WindowsDragItems>? outboundFiles;

    private async Task StartWindowsDragAsync(PointerPoint point, Task<WindowsDragItems> items)
    {
        outboundFiles = items;
        try
        {
            await ColumnScroll.StartDragAsync(point);
        }
        catch (Exception error) when (IsDragError(error))
        {
            if (!stopped) ShowNotice($"Couldn't drag to Windows. {error.Message}");
        }
        finally
        {
            // Clear first: a stuck outboundFiles would block every
            // later file drag for the rest of the session.
            outboundFiles = null;
            try { HighlightDropTarget(null); }
            catch (Exception error) when (IsDragError(error)) { }
        }
    }

    private static async Task<WindowsDragItems> PrepareWindowsItemsAsync(string[] sources)
    {
        try
        {
            var selected = sources.ToHashSet(LocalPaths.Comparer);
            string[] roots = sources.Where(path => !LocalPaths.Chain(Path.GetPathRoot(path)!, Path.GetDirectoryName(path)!)
                .Any(selected.Contains)).ToArray();
            var items = new List<IStorageItem>(roots.Length);
            foreach (string[] batch in roots.Chunk(8))
            {
                items.AddRange(await Task.WhenAll(batch.Select(OpenDragItemAsync)));
            }
            return new WindowsDragItems(items, null);
        }
        catch (Exception error) when (IsDragError(error))
        {
            return new WindowsDragItems([], error.Message);
        }

        static async Task<IStorageItem> OpenDragItemAsync(string path)
        {
            LocalPaths.RequireOrdinaryPath(path);
            return Directory.Exists(path)
                ? await StorageFolder.GetFolderFromPathAsync(path)
                : await StorageFile.GetFileFromPathAsync(path);
        }
    }

    private void DragPreviewFile(UIElement sender, DragStartingEventArgs args)
    {
        if (stopped || IsTransferring || PreviewCard.Visibility != Visibility.Visible || previewDragFile is not { } file)
        {
            args.Cancel = true;
            return;
        }

        try
        {
            args.Data.SetStorageItems([file], readOnly: true);
            args.Data.RequestedOperation = DataPackageOperation.Copy;
            args.AllowedOperations = DataPackageOperation.Copy;
        }
        catch (Exception error) when (IsDragError(error))
        {
            args.Cancel = true;
            ShowNotice($"Couldn't drag the preview file. {error.Message}");
        }
    }

    private async void SupplyWindowsFiles(UIElement sender, DragStartingEventArgs args)
    {
        if (outboundFiles is not { } pending)
        {
            args.Cancel = true;
            return;
        }

        var deferral = args.GetDeferral();
        try
        {
            WindowsDragItems prepared = await pending;
            if (prepared.Error is { } error)
            {
                args.Cancel = true;
                if (!stopped) ShowNotice($"Couldn't drag to Windows. {error}");
                return;
            }
            args.Data.SetStorageItems(prepared.Items, readOnly: true);
            args.Data.RequestedOperation = DataPackageOperation.Copy;
            args.AllowedOperations = DataPackageOperation.Copy;
            args.DragUI.SetContentFromDataPackage();
        }
        catch (Exception error) when (IsDragError(error))
        {
            args.Cancel = true;
            if (!stopped) ShowNotice($"Couldn't drag to Windows. {error.Message}");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private FolderDrop? FindWindowsDrop(DragEventArgs args) =>
        !stopped && !IsTransferring && navigationRequests.Count == 0 &&
        args.AllowedOperations.HasFlag(DataPackageOperation.Copy) && args.DataView.Contains(StandardDataFormats.StorageItems)
            ? FindDropFolder(args.GetPosition(this), args.GetPosition(null))
            : null;

    private void PreviewWindowsDrop(object sender, DragEventArgs args)
    {
        var target = FindWindowsDrop(args);
        HighlightDropTarget(target);
        args.AcceptedOperation = target is null ? DataPackageOperation.None : DataPackageOperation.Copy;
        if (target is not null)
        {
            args.DragUIOverride.Caption = $"Copy to {FolderName(target.Path)}";
            args.DragUIOverride.IsCaptionVisible = true;
        }
        args.Handled = true;
    }

    private async void ReceiveWindowsDrop(object sender, DragEventArgs args)
    {
        var target = FindWindowsDrop(args);
        HighlightDropTarget(null);
        args.Handled = true;
        args.AcceptedOperation = DataPackageOperation.None;
        if (target is null) return;

        string[] sources;
        var deferral = args.GetDeferral();
        try
        {
            var items = await args.DataView.GetStorageItemsAsync();
            if (items.Count == 0 || items.Any(item => string.IsNullOrWhiteSpace(item.Path)))
            {
                if (!stopped) ShowNotice("Drop files or folders saved on a local drive.");
                return;
            }
            sources = items.Select(item => LocalPaths.Normalize(item.Path)).ToArray();
            if (stopped || IsTransferring || navigationRequests.Count != 0 ||
                sources.Any(source => ContainsPath(source, target.Path)))
            {
                if (!stopped) ShowNotice("Drop the items in an available folder outside the selection.");
                return;
            }
            args.AcceptedOperation = DataPackageOperation.Copy;
        }
        catch (Exception error) when (IsDragError(error))
        {
            if (!stopped) ShowNotice($"Couldn't drop these items. {error.Message}");
            return;
        }
        finally
        {
            deferral.Complete();
        }

        await TransferAsync(sources, target.Path, FileTransferKind.Copy);
    }

    private static bool IsDragError(Exception error) => IsFileError(error) || error is COMException;

    private sealed record WindowsDragItems(IReadOnlyList<IStorageItem> Items, string? Error);
}
