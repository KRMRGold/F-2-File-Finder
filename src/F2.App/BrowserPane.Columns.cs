using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using F2.Core;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Input;
using VirtualKey = Windows.System.VirtualKey;

namespace F2.App;

public sealed partial class BrowserPane
{
    private FolderColumn GetColumn(ColumnNavigation state)
    {
        if (panes.TryGetValue(state, out var column))
        {
            return column;
        }

        column = CreateColumn(state);
        int index = navigation.Columns.TakeWhile(item => item != state).Count();
        panes.Add(state, column);
        ColumnStrip.Children.Insert(index, column.Panel);
        return column;
    }

    private FolderColumn CreateColumn(ColumnNavigation state)
    {
        const double resizeGap = 6;
        var panel = new Grid { Width = 250 + resizeGap };
        panel.ColumnDefinitions.Add(new ColumnDefinition());
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(resizeGap) });

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var card = new Border { Style = (Style)Resources["BrowserCard"], Child = content };
        panel.Children.Add(card);

        var header = new Grid { ColumnSpacing = 4, Margin = new Thickness(6, 6, 6, 3) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Button up = HeaderIcon("\uE74A", "Up to parent folder");
        var label = new TextBlock
        {
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var heading = new Button
        {
            Content = label, Height = 27, MinHeight = 0, MinWidth = 0, Padding = new Thickness(7, 1, 7, 1),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        Grid.SetColumn(heading, 1);
        Button sort = HeaderIcon("\uE8CB", "Sort column");
        Grid.SetColumn(sort, 2);
        sort.Flyout = CreateSortMenu(state);
        Button close = HeaderIcon("\uE711", "Close column");
        Grid.SetColumn(close, 3);
        header.Children.Add(up);
        header.Children.Add(heading);
        header.Children.Add(sort);
        header.Children.Add(close);
        content.Children.Add(header);

        var list = new ListView
        {
            Margin = new Thickness(4),
            SelectionMode = ListViewSelectionMode.Extended,
            Background = new SolidColorBrush(Colors.Transparent),
            ItemTemplate = (DataTemplate)Resources["BrowserRowTemplate"],
            ItemContainerStyle = (Style)Resources["BrowserItemStyle"],
            ItemContainerTransitions = new TransitionCollection(),
        };
        list.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("ms-appx:///BrowserRowStateBrushes.xaml"),
        });
        Grid.SetRow(list, 1);
        content.Children.Add(list);

        var footer = new TextBlock { Margin = new Thickness(9, 5, 9, 8), TextWrapping = TextWrapping.Wrap, FontSize = 11 };
        Grid.SetRow(footer, 2);
        content.Children.Add(footer);

        var divider = new Thumb
        {
            Style = (Style)Resources["ResizeGapStyle"],
        };
        AutomationProperties.SetName(divider, "Resize column");
        Grid.SetColumn(divider, 1);
        panel.Children.Add(divider);
        divider.DragDelta += (_, args) => panel.Width = Math.Clamp(panel.Width + args.HorizontalChange, 159 + resizeGap, 635 + resizeGap);

        var column = new FolderColumn(state, panel, card, list, footer, up, heading, label, sort, close);
        up.Click += async (_, _) =>
        {
            SetActive(state, explicitSelection: true);
            if (state.Parent is { } parent)
            {
                await NavigateAsync(state, parent);
            }
        };
        heading.Click += (_, _) =>
        {
            if (!suppressHeaderClick)
            {
                SetActive(state, explicitSelection: true);
            }
        };
        heading.AddHandler(PointerPressedEvent, new PointerEventHandler((_, args) => PrepareColumnDrag(column, args)),
            handledEventsToo: true);
        close.Click += (_, _) => CloseColumn(column);
        // Middle-click anywhere on the header closes the column, same path
        // and guards as the close button. The file list is not part of the
        // header, so middle-click there never closes.
        header.AddHandler(PointerPressedEvent, new PointerEventHandler((_, args) =>
        {
            if (args.GetCurrentPoint(header).Properties.IsMiddleButtonPressed)
            {
                args.Handled = true;
                CloseColumn(column);
            }
        }), handledEventsToo: true);
        WireList(column);
        card.ContextRequested += (_, args) => ShowFileMenu(column, args);
        return column;
    }

    private static readonly (FolderSort Sort, string Label)[] SortOptions =
    [
        (FolderSort.Newest, "Newest modified"),
        (FolderSort.Oldest, "Oldest modified"),
        (FolderSort.NameAscending, "Name A to Z"),
        (FolderSort.NameDescending, "Name Z to A"),
        (FolderSort.Largest, "Largest files"),
        (FolderSort.Smallest, "Smallest files"),
        (FolderSort.Type, "File type"),
    ];

    private MenuFlyout CreateSortMenu(ColumnNavigation state)
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        string group = Guid.NewGuid().ToString("N");
        foreach (var (sort, label) in SortOptions)
        {
            var option = new RadioMenuFlyoutItem { Text = label, GroupName = group };
            option.Click += (_, _) =>
            {
                state.Sort = sort;
                Render();
            };
            menu.Items.Add(option);
        }
        menu.Opening += (_, _) =>
        {
            int selected = Array.FindIndex(SortOptions, option => option.Sort == state.Sort);
            if (selected >= 0)
            {
                ((RadioMenuFlyoutItem)menu.Items[selected]).IsChecked = true;
            }
        };
        return menu;
    }

    private Button HeaderIcon(string glyph, string name)
    {
        var button = new Button
        {
            Style = (Style)Resources["ToolbarIcon"],
            Content = new FontIcon { Glyph = glyph, FontSize = 11 },
        };
        ToolTipService.SetToolTip(button, name);
        return button;
    }

    private void RenderColumn(FolderColumn column, HashSet<string> needed)
    {
        var state = column.Navigation;
        string name = FolderName(state.Path);
        bool active = navigation.Active == state;
        column.Label.Text = name;
        column.Heading.Background = active ? (Brush)Resources["ActiveColumnBrush"] : new SolidColorBrush(Colors.Transparent);
        ToolTipService.SetToolTip(column.Heading, navigation.Columns.Count > 1 ? $"{state.Path}\nDrag to reorder" : state.Path);
        AutomationProperties.SetName(column.Heading, $"Select {name} column");
        AutomationProperties.SetItemStatus(column.Heading, active ? "Active column" : "");
        AutomationProperties.SetName(column.Up, $"Up to parent of {name}");
        AutomationProperties.SetName(column.Sort, $"Sort {name} column");
        string sortLabel = SortOptions.First(option => option.Sort == state.Sort).Label;
        AutomationProperties.SetItemStatus(column.Sort, sortLabel);
        ToolTipService.SetToolTip(column.Sort, $"Sort · {sortLabel}");
        column.Sort.IsEnabled = !IsTransferring;
        AutomationProperties.SetName(column.Close, $"Close {name} column");
        bool searching = ShowingSearch(state);
        AutomationProperties.SetName(column.List, searching ? $"Search results in {name}" : $"{name} folder tree");
        column.Up.IsEnabled = !IsTransferring && state.Parent is not null && !HasRequest(state);
        column.Close.Visibility = navigation.Columns.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        column.Close.IsEnabled = !IsTransferring;

        var root = GetListing(state.Path);
        RenderRows(column, needed);
        FolderListing? failed = column.Rows.Where(row => row.IsExpanded)
            .Select(row => listings[row.Entry.Path]).FirstOrDefault(listing => listing.Error is not null);
        column.Footer.Text = (searching ? searchSummary : null) ?? root.Error ?? failed?.Error ??
            (root.ShowLoading ? "Loading…" : !root.IsLoading && root.Entries.Count == 0 ? "Empty folder" : "");
        column.Footer.Visibility = column.Footer.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderRows(FolderColumn column, HashSet<string> needed)
    {
        string root = column.Navigation.Path;
        needed.Add(root);
        ObservableCollection<BrowserRow> visibleRows = column.Rows;
        var existing = visibleRows.ToDictionary(row => row.Entry.Path, StringComparer.Ordinal);
        var rows = new List<BrowserRow>();
        bool searching = ShowingSearch(column.Navigation);
        var branches = new Stack<(BrowserEntry[] Entries, int Index, int Depth)>();
        BrowserEntry[] first = searching ? FolderSorting.Order(searchEntries, column.Navigation.Sort)
            : GetListing(root).SortedEntries(column.Navigation.Sort);
        branches.Push((first, 0, 0));
        while (branches.TryPop(out var branch))
        {
            if (branch.Index >= branch.Entries.Length)
            {
                continue;
            }

            BrowserEntry entry = branch.Entries[branch.Index];
            branches.Push((branch.Entries, branch.Index + 1, branch.Depth));
            bool expanded = !searching && entry.IsFolder && !entry.IsLink && column.Navigation.IsExpanded(entry.Path);
            string? relative = searching ? Path.GetRelativePath(root, entry.Path) : null;
            if (!existing.TryGetValue(entry.Path, out var row) || row.Entry != entry || row.Depth != branch.Depth ||
                row.RelativePath != relative)
            {
                row = new BrowserRow(entry, branch.Depth, relative);
            }
            row.SetExpanded(expanded);
            row.SetGitState(entry.IsLink ? GitPathState.None : gitPaths.Get(entry.Path, entry.IsFolder));
            row.SetCut(fileClipboard is { Kind: FileTransferKind.Move } clipboard &&
                       clipboard.Sources.Contains(entry.Path, LocalPaths.Comparer));
            rows.Add(row);
            if (expanded)
            {
                needed.Add(entry.Path);
                branches.Push((GetListing(entry.Path).SortedEntries(column.Navigation.Sort), 0, branch.Depth + 1));
            }
        }

        int start = 0;
        while (start < visibleRows.Count && start < rows.Count && visibleRows[start] == rows[start])
        {
            start++;
        }
        int end = 0;
        while (end < visibleRows.Count - start && end < rows.Count - start &&
               visibleRows[^(end + 1)] == rows[^(end + 1)])
        {
            end++;
        }
        for (int i = visibleRows.Count - end - 1; i >= start; i--)
        {
            visibleRows.RemoveAt(i);
        }
        for (int i = start; i < rows.Count - end; i++)
        {
            visibleRows.Insert(i, rows[i]);
        }

        RestoreSelection(column.List, visibleRows);
    }

    private void RestoreSelection(ListView list, IEnumerable<BrowserRow> rows)
    {
        foreach (BrowserRow old in list.SelectedItems.OfType<BrowserRow>()
                     .Where(row => !navigation.Selected.Contains(row.Entry.Path)).ToArray())
        {
            list.SelectedItems.Remove(old);
        }

        if (navigation.Selected.Count > 0)
        {
            foreach (BrowserRow row in rows.Where(row => navigation.Selected.Contains(row.Entry.Path)))
            {
                if (!list.SelectedItems.Contains(row))
                {
                    list.SelectedItems.Add(row);
                }
            }
        }
    }

    private void WireList(FolderColumn column)
    {
        ListView list = column.List;
        // A right press selects for the context menu; that selection change
        // must not switch or close the viewer. The next left press clears
        // the suppression so ordinary clicking switches as before.
        list.AddHandler(PointerPressedEvent, new PointerEventHandler((_, args) =>
        {
            var properties = args.GetCurrentPoint(list).Properties;
            if (properties.IsRightButtonPressed)
            {
                previewRightClickSuppressed = true;
                explicitPickPath = null;
            }
            else if (properties.IsLeftButtonPressed || args.Pointer.PointerDeviceType != PointerDeviceType.Mouse)
            {
                previewRightClickSuppressed = false;
                // Remember a plain press on a previewable file: if it
                // becomes a tap it is an explicit pick (new tab /
                // jump), and the selection-driven update must not
                // retitle the active tab before the tap lands. A drag
                // clears the pick instead (see DropFiles).
                var hit = args.Pointer.PointerDeviceType == PointerDeviceType.Mouse
                    ? FindFileClickRow(args.OriginalSource) : FindRow(args.OriginalSource);
                explicitPickPath = hit is { } row && IsPreviewable(row.Entry) &&
                    !ModifierDown(VirtualKey.Control) && !ModifierDown(VirtualKey.Shift)
                    ? row.Entry.Path : null;
                explicitPickAt = DateTimeOffset.UtcNow;
            }
        }), handledEventsToo: true);
        list.SelectionChanged += (_, args) =>
        {
            if (updating)
            {
                return;
            }

            SetActive(column.Navigation);
            navigation.UpdateSelection(args.AddedItems.OfType<BrowserRow>().Select(row => row.Entry.Path),
                args.RemovedItems.OfType<BrowserRow>().Select(row => row.Entry.Path));
            if (args.AddedItems.Count == 1 && args.AddedItems[0] is BrowserRow row)
            {
                navigation.Focus(row.Entry.Path);
            }
            ScheduleRender();
        };
        list.AddHandler(TappedEvent, new TappedEventHandler((_, args) =>
        {
            if (updating || suppressTap)
            {
                return;
            }
            SetActive(column.Navigation, explicitSelection: true);
            var hit = args.PointerDeviceType == PointerDeviceType.Mouse
                ? FindFileClickRow(args.OriginalSource) : FindRow(args.OriginalSource);
            if (hit is not { } row)
            {
                if (!ModifierDown(VirtualKey.Control)) SelectOnly(column, null);
                column.Heading.Focus(FocusState.Pointer);
                ScheduleRender();
                return;
            }

            // Extended selection owns the selected rows and the Shift range anchor.
            navigation.Focus(row.Entry.Path);
            if (IsPreviewable(row.Entry) && !previewRightClickSuppressed &&
                !ModifierDown(VirtualKey.Control) && !ModifierDown(VirtualKey.Shift))
            {
                ShowPreviewForTap(row.Entry.Path);
            }
            if (!ModifierDown(VirtualKey.Control) && !ModifierDown(VirtualKey.Shift) &&
                !ShowingSearch(column.Navigation) && row.Entry.IsFolder && !row.Entry.IsLink)
            {
                QueueExpansion(column, row);
            }
            ScheduleRender();
        }), handledEventsToo: true);
        list.GotFocus += (_, _) =>
        {
            if (!updating && FocusManager.GetFocusedElement(XamlRoot) is ListViewItem
                { FocusState: FocusState.Keyboard, Content: BrowserRow row })
            {
                SetActive(column.Navigation);
                navigation.Focus(row.Entry.Path);
            }
        };
        list.DoubleTapped += async (_, args) =>
        {
            if (!suppressTap && !ModifierDown(VirtualKey.Control) && !ModifierDown(VirtualKey.Shift) &&
                (args.PointerDeviceType == PointerDeviceType.Mouse
                    ? FindFileClickRow(args.OriginalSource) : FindRow(args.OriginalSource)) is { } row)
            {
                args.Handled = true;
                SetActive(column.Navigation, explicitSelection: true);
                await ActivateAsync(row.Entry, column.Navigation);
            }
        };
        list.AddHandler(KeyDownEvent, new KeyEventHandler(async (_, args) =>
        {
            if (updating)
            {
                return;
            }
            // Keyboard selection is explicit, like a left click.
            previewRightClickSuppressed = false;

            SetActive(column.Navigation);
            if (args.Key == VirtualKey.A && ModifierDown(VirtualKey.Control) && !ModifierDown(VirtualKey.Shift))
            {
                args.Handled = true;
                if (!IsTransferring)
                {
                    list.SelectAll();
                }
                return;
            }
            if ((FindRow(args.OriginalSource) ?? list.SelectedItem as BrowserRow) is not { } row)
            {
                return;
            }
            if (args.Key == VirtualKey.Enter)
            {
                args.Handled = true;
                await ActivateAsync(row.Entry, column.Navigation);
            }
            else if (!ShowingSearch(column.Navigation) && row.Entry.IsFolder && !row.Entry.IsLink &&
                     !ModifierDown(VirtualKey.Menu) &&
                     args.Key is VirtualKey.Right or VirtualKey.Left)
            {
                args.Handled = true;
                CancelExpansion(column, row.Entry.Path);
                SetExpansion(column, row, args.Key == VirtualKey.Right);
            }
        }), handledEventsToo: true);
    }

    private static bool ModifierDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private async Task ActivateAsync(BrowserEntry entry, ColumnNavigation column)
    {
        if (panes.TryGetValue(column, out var pane))
        {
            CancelExpansion(pane, entry.Path);
        }
        if (IsTransferring)
        {
            return;
        }
        if (entry.IsLink)
        {
            if (!entry.IsFolder)
            {
                ShowNotice("This file is a link. Browse to the original file to edit it.");
                return;
            }

            try
            {
                string target = await Task.Run(() => FolderReader.ResolveFolderLink(entry.Path));
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot, Title = "Open folder link?",
                    Content = $"Open {target} in a new column?",
                    PrimaryButtonText = "Open target", CloseButtonText = "Cancel",
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    await OpenPathAsync(target, column, mode: FolderOpenMode.Adjacent);
                }
            }
            catch (Exception error) when (IsFileError(error) || error is InvalidOperationException)
            {
                ShowNotice(error.Message);
            }
        }
        else if (entry.IsFolder)
        {
            await NavigateAsync(column, entry.Path, mode: FolderOpenMode.Adjacent);
        }
        else if (Path.GetExtension(entry.Name).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                 Path.GetExtension(entry.Name).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            // PDFs preview in the card; opening one means the default app,
            // not the text editor.
            await OpenDefaultAsync(entry.Path);
        }
        else if (IsTextPreview(entry.Path) && !HasGitConflict(entry.Path))
        {
            // The preview page is the editor; double-click/Enter just puts
            // the caret in it instead of popping the editor pane up. The
            // pane (tabs, Markdown preview) stays in the code for conflict
            // resolution and a possible future option near Open with.
            FocusInlinePage(entry.Path);
        }
        else
        {
            OpenDocument?.Invoke(entry.Path);
        }
    }

    private void QueueExpansion(FolderColumn column, BrowserRow row)
    {
        string path = row.Entry.Path;
        string root = column.Navigation.Path;
        CancelExpansion(column, path);

        // WinUI raises Tapped before DoubleTapped for the same gesture.
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(GetDoubleClickTime());
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (column.PendingExpansions.GetValueOrDefault(path) != timer)
            {
                return;
            }

            column.PendingExpansions.Remove(path);
            if (!stopped && !suppressTap && !IsTransferring && !HasRequest(column.Navigation) &&
                LocalPaths.Comparer.Equals(column.Navigation.Path, root) && column.Rows.Contains(row))
            {
                SetExpansion(column, row, !row.IsExpanded);
            }
        };
        column.PendingExpansions.Add(path, timer);
        timer.Start();
    }

    private static void CancelExpansion(FolderColumn column, string path)
    {
        if (column.PendingExpansions.Remove(path, out var timer))
        {
            timer.Stop();
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDoubleClickTime();

    private void SetExpansion(FolderColumn column, BrowserRow row, bool open)
    {
        column.Navigation.SetExpanded(row.Entry.Path, open);
        notice = null;
        Render();
    }

    private static BrowserRow? FindRow(object? element)
    {
        for (var current = element as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is ButtonBase)
            {
                return null;
            }
            if (current is ListViewItem { Content: BrowserRow row })
            {
                return row;
            }
        }
        return null;
    }

    private sealed record FolderColumn(
        ColumnNavigation Navigation, Grid Panel, Border Card, ListView List, TextBlock Footer,
        Button Up, Button Heading, TextBlock Label, Button Sort, Button Close)
    {
        public ObservableCollection<BrowserRow> Rows { get; } = InitializeRows(List);
        public Dictionary<string, DispatcherQueueTimer> PendingExpansions { get; } = new(LocalPaths.Comparer);

        public void CancelExpansions()
        {
            foreach (var timer in PendingExpansions.Values)
            {
                timer.Stop();
            }
            PendingExpansions.Clear();
        }

        private static ObservableCollection<BrowserRow> InitializeRows(ListView list)
        {
            ObservableCollection<BrowserRow> rows = [];
            list.ItemsSource = rows;
            return rows;
        }
    }
}
