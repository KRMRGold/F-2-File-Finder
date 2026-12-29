using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace F2.App;

public sealed partial class BrowserPane
{
    internal nint ShellOwner { get; set; }
    internal Func<string[], bool>? HasOpenDocuments { get; set; }

    private BrowserEntry[] SelectedEntries(FolderColumn column) => column.Rows
        .Where(row => navigation.Selected.Contains(row.Entry.Path)).Select(row => row.Entry).ToArray();

    private void SelectOnly(FolderColumn column, BrowserRow? row)
    {
        navigation.UpdateSelection(row is null ? [] : [row.Entry.Path], navigation.Selected.ToArray());
        updating = true;
        try
        {
            if (row is null || column.List.SelectedItems.Count != 1 || column.List.SelectedItem != row)
            {
                column.List.SelectedItems.Clear();
                if (row is not null)
                {
                    column.List.SelectedItems.Add(row);
                }
            }
        }
        finally
        {
            updating = false;
        }
    }

    private void ShowFileMenu(FolderColumn column, ContextRequestedEventArgs args)
    {
        if (IsTransferring)
        {
            return;
        }

        SetActive(column.Navigation);
        BrowserRow? row = FindRow(args.OriginalSource);
        var menu = new MenuFlyout();
        if (row is not null)
        {
            if (!navigation.Selected.Contains(row.Entry.Path))
            {
                SelectOnly(column, row);
            }
            if (column.List.ContainerFromItem(row) is ListViewItem container)
            {
                container.Focus(FocusState.Programmatic);
            }
            navigation.Focus(row.Entry.Path);
            ScheduleRender();

            BrowserEntry[] selection = SelectedEntries(column);
            bool canChange = selection.Length > 0 && selection.All(item => !item.IsLink);
            // Explorer order: open, clipboard, outputs, rename,
            // delete (separated, destructive), properties last.
            menu.Items.Add(FileCommand("Open", "\uE8E5", "Enter", async () => await ActivateAsync(row.Entry, column.Navigation)));
            AddOpenCommands(menu, row.Entry);
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(FileCommand("Cut", "\uE8C6", "Ctrl+X", () => StageSelection(FileTransferKind.Move), canChange));
            menu.Items.Add(FileCommand("Copy", "\uE8C8", "Ctrl+C", () => StageSelection(FileTransferKind.Copy), canChange));
            menu.Items.Add(FileCommand(selection.Length > 1 ? "Copy paths" : "Copy path", "\uE71B", "",
                () => CopyPaths(selection)));
            if (row.Entry is { IsFolder: true, IsLink: false })
            {
                menu.Items.Add(FileCommand("Paste into folder", "\uE77F", "",
                    async () => await PasteAsync(row.Entry.Path), WindowsFileClipboard.HasFiles));
            }
            AddOutputCommands(menu, selection, canChange);
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(FileCommand("Rename", "\uE8AC", "F2", async () => await RenameAsync(row.Entry),
                canChange && selection.Length == 1));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(FileCommand("Delete", "\uE74D", "Delete", async () => await DeleteAsync(selection), canChange));
            if (!row.Entry.IsLink) AddProperties(menu, row.Entry.Path);
        }
        else
        {
            SelectOnly(column, null);
            column.Heading.Focus(FocusState.Programmatic);
            ScheduleRender();
            menu.Items.Add(FileCommand("Paste", "\uE77F", "Ctrl+V",
                async () => await PasteAsync(column.Navigation.Path), WindowsFileClipboard.HasFiles));
            menu.Items.Add(FileCommand("New file", "\uE8A5", "",
                async () => await CreateEntryAsync(column.Navigation.Path, folder: false)));
            menu.Items.Add(FileCommand("New folder", "\uE8F4", "Ctrl+Shift+N", async () => await NewFolderAsync(column.Navigation.Path)));
            if (undo.TryPeek(out UndoStep? step))
            {
                menu.Items.Add(FileCommand($"Undo {step.Action.ToLowerInvariant()}", "\uE7A7", "Ctrl+Z", async () => await UndoAsync()));
            }
            if (redo.TryPeek(out UndoStep? next))
                menu.Items.Add(FileCommand($"Redo {next.Action.ToLowerInvariant()}", "\uE7A6", "Ctrl+Y", async () => await UndoAsync(true)));
            menu.Items.Add(new MenuFlyoutSeparator());
            AddFolderOpenCommands(menu, column.Navigation.Path);
            AddProperties(menu, column.Navigation.Path);
        }

        args.Handled = true;
        if (args.TryGetPosition(column.Card, out var point))
        {
            menu.ShowAt(column.Card, point);
        }
        else if (row is not null && column.List.ContainerFromItem(row) is FrameworkElement anchor)
        {
            menu.ShowAt(anchor);
        }
        else
        {
            menu.ShowAt(column.Heading);
        }
    }

    private void CopyPaths(BrowserEntry[] selection)
    {
        if (selection.Length == 0) return;
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(string.Join(Environment.NewLine,
            selection.Select(entry => entry.Path)));
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        // The text replaces any staged cut/copy on the clipboard.
        fileClipboard = null;
        notice = selection.Length == 1
            ? "Copied path." : $"Copied {selection.Length} paths.";
        Render();
    }

    private static MenuFlyoutItem FileCommand(string label, string glyph, string shortcut, Action execute, bool enabled = true)
    {
        var item = new MenuFlyoutItem
        {
            Text = label, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled,
            KeyboardAcceleratorTextOverride = shortcut,
        };
        item.Click += (_, _) => execute();
        return item;
    }

    private Task RenameAsync(BrowserEntry entry)
    {
        if (IsTransferring || navigationRequests.Count > 0 || entry.IsLink || IsEditorBusy?.Invoke() == true)
        {
            return Task.CompletedTask;
        }

        string title = entry.IsFolder ? "Rename folder" : "Rename file";
        string stem = entry.IsFolder ? entry.Name : Path.GetFileNameWithoutExtension(entry.Name);
        return ShowNameDialogAsync(title, "Rename", entry.Name, stem.Length > 0 ? stem.Length : entry.Name.Length,
            async newName =>
            {
                string renamed = await Task.Run(() => FileEdits.Rename(entry.Path, newName));
                if (!StringComparer.Ordinal.Equals(entry.Path, renamed))
                {
                    ApplyMovedItem(entry.Path, renamed, consumeCut: false);
                    navigation.UpdateSelection([renamed], []);
                    navigation.Focus(renamed);
                    InvalidateChangedListings([entry.Path], Path.GetDirectoryName(renamed)!);
                    UpdateAddress();
                    await RecordMovesAsync("Rename", [new TransferredItem(entry.Path, renamed)]);
                }
                notice = $"Renamed to “{Path.GetFileName(renamed)}”.";
            });
    }

    private async void CreateFileSelected(object sender, RoutedEventArgs args)
    {
        if (navigation.Active is { } active)
        {
            await CreateEntryAsync(active.Path, folder: false);
        }
    }

    private async void CreateFolderSelected(object sender, RoutedEventArgs args)
    {
        if (navigation.Active is { } active)
        {
            await NewFolderAsync(active.Path);
        }
    }

    private Task NewFolderAsync(string parent) => CreateEntryAsync(parent, folder: true);

    private Task CreateEntryAsync(string parent, bool folder)
    {
        if (IsTransferring || navigationRequests.Count > 0)
        {
            return Task.CompletedTask;
        }

        string title = folder ? "New folder" : "New file";
        string defaultName = folder ? title : title + ".txt";
        return ShowNameDialogAsync(title, "Create", defaultName, title.Length, async name =>
        {
            string path = await Task.Run(() => folder ? FileEdits.CreateFolder(parent, name) : FileEdits.CreateFile(parent, name));
            await RecordCreatedFilesAsync(title, [path]);
            navigation.UpdateSelection([path], navigation.Selected.ToArray());
            navigation.Focus(path);
            InvalidateChangedListings([], parent);
            notice = $"Created “{name}”.";
        });
    }

    private async Task ShowNameDialogAsync(string title, string action, string name, int selectionLength,
        Func<string, Task> apply)
    {
        var input = new TextBox { Text = name, Header = "Name" };
        AutomationProperties.SetName(input, "New name");
        var errorText = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var fields = new StackPanel { Spacing = 8 };
        fields.Children.Add(input);
        fields.Children.Add(errorText);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = title,
            PrimaryButtonText = action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
            Content = fields,
        };
        dialog.Opened += (_, _) =>
        {
            input.Focus(FocusState.Programmatic);
            input.Select(0, selectionLength);
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            IsTransferring = true;
            try
            {
                await apply(input.Text);
            }
            catch (Exception error) when (IsFileError(error))
            {
                args.Cancel = true;
                errorText.Text = error.Message;
                errorText.Visibility = Visibility.Visible;
            }
            finally
            {
                IsTransferring = false;
                Render();
                deferral.Complete();
            }
        };
        await dialog.ShowAsync();
        FocusActiveColumnIfNeeded();
    }

    private void FocusActiveColumnIfNeeded()
    {
        if (navigation.Active is { } active && panes.TryGetValue(active, out var column) &&
            (FocusManager.GetFocusedElement(XamlRoot) is not FrameworkElement { FocusState: not FocusState.Unfocused } focused ||
             ReferenceEquals(focused, PathBox) || ReferenceEquals(focused, this)))
        {
            column.Heading.Focus(FocusState.Programmatic);
        }
    }

    private async Task DeleteAsync(BrowserEntry[] entries)
    {
        if (IsTransferring || navigationRequests.Count > 0 || entries.Length == 0)
        {
            return;
        }
        if (entries.Any(entry => entry.IsLink))
        {
            ShowNotice("Select ordinary files or folders to delete.");
            return;
        }

        string[] sources = entries.Select(entry => entry.Path).ToArray();
        if (IsEditorBusy?.Invoke() == true || HasOpenDocuments?.Invoke(sources) == true)
        {
            ShowNotice("Save or discard unsaved edits in the affected files before deleting.", actionable: true);
            return;
        }

        IsTransferring = true;
        ShowNotice("Deleting…", progress: true);
        try
        {
            RecycleResult result = await RecycleBin.SendAsync(sources, ShellOwner);
            var restore = new Queue<UndoItem>();
            foreach (RecycledItem item in result.Completed)
            {
                ApplyRemovedItem(item.OriginalPath);
                if (item.RecyclePath is not null)
                {
                    restore.Enqueue(new UndoItem(item.OriginalPath, Recycled: item));
                }
            }
            if (restore.Count > 0)
            {
                RecordStep(new UndoStep("Delete", restore));
            }
            InvalidateChangedListings(result.Completed.Select(item => item.OriginalPath).ToArray());
            UpdateAddress();
            int count = result.Completed.Count;
            string summary = $"Deleted {count:N0} {(count == 1 ? "item" : "items")}.";
            if (count > 0 && restore.Count == count)
            {
                summary += " Press Ctrl+Z to restore.";
            }
            SetNotice(result.Error is null ? summary : count == 0 ? result.Error : $"{summary} {result.Error}", actionable: result.Error is not null);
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
        await ReadRecycleColumnAsync();
    }
}
