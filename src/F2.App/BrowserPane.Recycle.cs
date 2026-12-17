using System.Runtime.InteropServices;
using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace F2.App;

public sealed partial class BrowserPane
{
    private bool recycleBusy;
    private bool recycleConfirming;

    private async void OpenRecycleColumn(object sender, RoutedEventArgs args)
    {
        if (RecycleColumn.Visibility == Visibility.Visible)
        {
            if (RecycleClose.IsEnabled) CloseRecycleColumn(sender, args);
            return;
        }

        RecycleColumn.Visibility = Visibility.Visible;
        Render();
        RecycleColumn.UpdateLayout();
        RecycleColumn.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true });
        RecycleRefresh.Focus(FocusState.Programmatic);
        await ReadRecycleColumnAsync();
    }

    private void CloseRecycleColumn(object sender, RoutedEventArgs args)
    {
        RecycleColumn.Visibility = Visibility.Collapsed;
        Render();
        RecycleBinButton.Focus(FocusState.Programmatic);
    }

    private async void RefreshRecycleColumn(object sender, RoutedEventArgs args) => await ReadRecycleColumnAsync();

    private async Task ReadRecycleColumnAsync(string? message = null)
    {
        if (stopped || recycleBusy || RecycleColumn.Visibility != Visibility.Visible) return;
        recycleBusy = true;
        UpdateRecycleControls();
        RecycleFeedback.Text = message ?? "Loading deleted items…";
        try
        {
            RecycleBinEntry[] entries = await RecycleBin.ListAsync();
            if (!stopped)
            {
                RecycleItems.ItemsSource = entries;
                RecycleFeedback.Text = message ?? (entries.Length == 0 ? "The Recycle Bin is empty."
                    : $"{entries.Length:N0} {(entries.Length == 1 ? "deleted item" : "deleted items")}");
            }
        }
        catch (Exception error) when (IsFileError(error) || error is COMException)
        {
            if (!stopped)
            {
                RecycleItems.ItemsSource = null;
                RecycleFeedback.Text = $"Could not read the Recycle Bin. {error.Message}";
            }
        }
        finally
        {
            recycleBusy = false;
            if (!stopped) UpdateRecycleControls();
        }
    }

    private void RecycleSelectionChanged(object sender, SelectionChangedEventArgs args) => UpdateRecycleControls();

    private void UpdateRecycleControls()
    {
        if (RecycleEmpty is null) return;
        bool ready = !recycleBusy && !recycleConfirming && !IsTransferring && navigationRequests.Count == 0;
        RecycleRefresh.IsEnabled = ready;
        RecycleClose.IsEnabled = !recycleConfirming && !IsTransferring;
        RecycleRestore.IsEnabled = RecycleDelete.IsEnabled = ready && RecycleItems.SelectedItems.Count > 0;
        RecycleEmpty.IsEnabled = ready && RecycleItems.Items.Count > 0;
    }

    private bool IsRecycleInput(object source)
    {
        for (var element = source as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (ReferenceEquals(element, RecycleColumn)) return true;
        }
        return false;
    }

    private async void RestoreRecycleSelection(object sender, RoutedEventArgs args)
    {
        if (!RecycleRestore.IsEnabled) return;
        RecycleBinEntry[] selected = RecycleItems.SelectedItems.OfType<RecycleBinEntry>().ToArray();
        await ChangeRecycleBinAsync(selected, restore: true);
    }

    private async void DeleteRecycleSelection(object sender, RoutedEventArgs args)
    {
        if (!RecycleDelete.IsEnabled) return;
        RecycleBinEntry[] selected = RecycleItems.SelectedItems.OfType<RecycleBinEntry>().ToArray();
        string detail = selected.Length == 1
            ? $"Permanently delete “{selected[0].Name}” from the Recycle Bin? This cannot be undone."
            : $"Permanently delete the {selected.Length:N0} selected items? This cannot be undone.";
        if (await ConfirmRecycleActionAsync("Delete permanently", detail))
        {
            await ChangeRecycleBinAsync(selected, restore: false);
        }
    }

    private async void EmptyRecycleColumn(object sender, RoutedEventArgs args)
    {
        if (RecycleEmpty.IsEnabled && await ConfirmRecycleActionAsync("Empty Recycle Bin",
            "Permanently delete all items in the Windows Recycle Bin on all drives? This cannot be undone."))
        {
            await ChangeRecycleBinAsync([], restore: false, empty: true);
        }
    }

    private async Task<bool> ConfirmRecycleActionAsync(string title, string detail)
    {
        recycleConfirming = true;
        UpdateRecycleControls();
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = title,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            recycleConfirming = false;
            if (!stopped) UpdateRecycleControls();
        }
    }

    private async Task ChangeRecycleBinAsync(RecycleBinEntry[] selected, bool restore, bool empty = false)
    {
        if (stopped || recycleBusy || IsTransferring || navigationRequests.Count != 0) return;
        IsTransferring = true;
        Render();
        RecycleFeedback.Text = restore ? "Restoring…" : "Deleting…";
        int completed = 0;
        var removedPaths = new HashSet<string>(LocalPaths.Comparer);
        var restored = new List<string>();
        string? failure = null;
        try
        {
            if (empty)
            {
                await RecycleBin.EmptyAsync(ShellOwner);
                removedPaths.UnionWith(undo.Concat(redo).SelectMany(step => step.Items)
                    .Select(item => item.Recycled?.RecyclePath).OfType<string>());
            }
            else
            {
                foreach (RecycleBinEntry entry in selected)
                {
                    if (restore)
                    {
                        await RecycleBin.RestoreAsync(entry.Item, ShellOwner);
                        restored.Add(entry.Item.OriginalPath);
                        if (!stopped) InvalidateChangedListings([], entry.OriginalFolder);
                    }
                    else
                    {
                        await RecycleBin.DeletePermanentlyAsync(entry, ShellOwner);
                    }
                    if (entry.Item.RecyclePath is { } path) removedPaths.Add(path);
                    completed++;
                }
            }
        }
        catch (Exception error) when (IsFileError(error) || error is COMException)
        {
            failure = error.Message;
        }
        finally
        {
            if (restored.Count > 0) await RecordCreatedFilesAsync("Restore", restored);
            if (removedPaths.Count > 0) ForgetRecycledUndoEntries(removedPaths);
            IsTransferring = false;
            if (!stopped) Render();
        }

        string summary = empty ? "Emptied the Recycle Bin."
            : $"{(restore ? "Restored" : "Permanently deleted")} {completed:N0} {(completed == 1 ? "item" : "items")}.";
        await ReadRecycleColumnAsync(failure is null ? summary : completed == 0 ? failure : $"{summary} {failure}");
    }
}
