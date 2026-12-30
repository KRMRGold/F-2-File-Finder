using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Input;
using Windows.Foundation;

namespace F2.App;

public sealed partial class BrowserPane
{
    private FileDrag? fileDrag;
    private FolderDrop? folderDrop;
    private bool suppressTap;
    private DateTimeOffset lastMediaClick;

    private void WireFileDrag()
    {
        ColumnScroll.AllowDrop = true;
        ColumnScroll.DragEnter += PreviewWindowsDrop;
        ColumnScroll.DragOver += PreviewWindowsDrop;
        ColumnScroll.DragLeave += (_, _) => HighlightDropTarget(null);
        ColumnScroll.Drop += ReceiveWindowsDrop;
        ColumnScroll.DragStarting += SupplyWindowsFiles;

        AddHandler(PointerPressedEvent, new PointerEventHandler(PrepareDrag), handledEventsToo: true);
        AddHandler(PointerMovedEvent, new PointerEventHandler(TrackDrag), handledEventsToo: true);
        AddHandler(PointerReleasedEvent, new PointerEventHandler(DropFiles), handledEventsToo: true);
        AddHandler(PointerCanceledEvent, new PointerEventHandler(CancelDrag), handledEventsToo: true);
        // The preview card is reparented into its own window when popped
        // out, so its pointer events no longer bubble to this pane. The
        // same handlers on the card keep media click play/pause and
        // drag-to-copy working there; IsActiveDragHost ensures only one
        // of the two hosts acts per event, so docked behavior never
        // double-fires. The pane itself always acts: popping the viewer
        // out must not kill file/column dragging in the main window
        // (it did — the old gate switched the pane off while popped).
        PreviewCard.AddHandler(PointerPressedEvent, new PointerEventHandler(PrepareDrag), handledEventsToo: true);
        PreviewCard.AddHandler(PointerMovedEvent, new PointerEventHandler(TrackDrag), handledEventsToo: true);
        PreviewCard.AddHandler(PointerReleasedEvent, new PointerEventHandler(DropFiles), handledEventsToo: true);
        PreviewCard.AddHandler(PointerCanceledEvent, new PointerEventHandler(CancelDrag), handledEventsToo: true);
        PointerCaptureLost += (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, this))
            {
                CancelDrag(this, args);
            }
        };
        PreviewCard.PointerCaptureLost += (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, PreviewCard))
            {
                CancelDrag(PreviewCard, args);
            }
        };
    }

    // The pane hosts main-window drags (files, columns, marquee, and
    // the docked preview card, whose events bubble up to it). The card
    // hosts only while popped out, when its events cannot reach the
    // pane; docked, the card handler stays silent so the bubbled pane
    // handler is the only one that acts.
    private bool IsActiveDragHost(object sender) =>
        ReferenceEquals(sender, this) ||
        (PreviewPoppedOut && ReferenceEquals(sender, PreviewCard));

    private void PrepareDrag(object sender, PointerRoutedEventArgs args)
    {
        if (!IsActiveDragHost(sender)) return;
        var host = (FrameworkElement)sender;
        if (args.Pointer.PointerDeviceType != PointerDeviceType.Mouse)
        {
            suppressTap = false;
            return;
        }

        if (outboundFiles is not null) return;

        FinishDrag();
        FinishMarquee();
        // A column drag prepared by this same press (heading handler
        // runs first, bubbling) must survive; one left over from an
        // earlier pointer whose release was never delivered must not
        // hijack this press's moves.
        if (columnDrag is { } staleColumn &&
            staleColumn.Pointer.PointerId != args.Pointer.PointerId)
        {
            FinishColumnDrag();
        }
        suppressTap = false;
        var point = args.GetCurrentPoint(host);
        if (IsTransferring || navigationRequests.Count > 0 || !point.Properties.IsLeftButtonPressed)
        {
            return;
        }
        if (ReferenceEquals(args.OriginalSource, MediaDragSurface) && previewDragFile is { } media)
        {
            fileDrag = new FileDrag(args.Pointer, point.Position, [media.Path], host, CopyOnly: true)
            {
                WindowsItems = Task.FromResult(new WindowsDragItems([media], null))
            };
            return;
        }
        if (FindDragColumn(args.OriginalSource) is not { } column)
        {
            return;
        }

        var row = FindFileClickRow(args.OriginalSource);
        if (row is null)
        {
            SetActive(column.Navigation);
            marquee = new Marquee(column, args.Pointer, point.Position,
                ModifierDown(Windows.System.VirtualKey.Control) ? navigation.Selected.ToArray() : []);
            return;
        }
        if (row.Entry.IsLink)
        {
            return;
        }

        BrowserEntry[] entries = navigation.Selected.Contains(row.Entry.Path) ? SelectedEntries(column) : [row.Entry];
        if (entries.Any(entry => entry.IsLink))
        {
            return;
        }
        string[] sources = entries.Select(entry => entry.Path).ToArray();
        fileDrag = new FileDrag(args.Pointer, point.Position, sources, host);
    }

    private async void TrackDrag(object sender, PointerRoutedEventArgs args)
    {
        if (!IsActiveDragHost(sender)) return;
        if (columnDrag?.Pointer.PointerId == args.Pointer.PointerId)
        {
            TrackColumnDrag(args);
            return;
        }
        if (marquee?.Pointer.PointerId == args.Pointer.PointerId)
        {
            TrackMarquee(args);
            return;
        }
        if (fileDrag is not { } drag || drag.Pointer.PointerId != args.Pointer.PointerId)
        {
            return;
        }

        var host = (FrameworkElement)sender;
        var point = args.GetCurrentPoint(host);
        if (!point.Properties.IsLeftButtonPressed)
        {
            FinishDrag();
            return;
        }
        if (!suppressTap)
        {
            const double dragThreshold = 6;
            if (Math.Abs(point.Position.X - drag.Start.X) < dragThreshold &&
                Math.Abs(point.Position.Y - drag.Start.Y) < dragThreshold)
            {
                return;
            }

            if (!host.CapturePointer(args.Pointer))
            {
                FinishDrag();
                return;
            }
            suppressTap = true;
            drag.WindowsItems ??= PrepareWindowsItemsAsync(drag.Sources);
        }

        args.Handled = true;
        if (!new Rect(0, 0, host.ActualWidth, host.ActualHeight).Contains(point.Position))
        {
            var screenPoint = args.GetCurrentPoint(null);
            FinishDrag();
            await StartWindowsDragAsync(screenPoint, drag.WindowsItems!);
            return;
        }
        // Drop targets and the drag badge live in the main window, so
        // only pane-hosted drags show them — including main-window
        // drags while the viewer is popped out. A card-hosted drag in
        // the pop-out does nothing on release inside that window, and
        // leaving it starts the Windows drag above.
        if (ReferenceEquals(drag.Host, this))
        {
            UpdateDrop(FindDrop(args, drag), point.Position);
        }
    }

    private async void DropFiles(object sender, PointerRoutedEventArgs args)
    {
        if (!IsActiveDragHost(sender)) return;
        if (columnDrag?.Pointer.PointerId == args.Pointer.PointerId)
        {
            DropColumn(args);
            return;
        }
        if (marquee?.Pointer.PointerId == args.Pointer.PointerId)
        {
            args.Handled |= suppressTap;
            FinishMarquee();
            return;
        }
        if (fileDrag is not { } drag || drag.Pointer.PointerId != args.Pointer.PointerId)
        {
            return;
        }

        bool dragged = suppressTap;
        FolderDrop? target = dragged && ReferenceEquals(drag.Host, this)
            ? FindDrop(args, drag) : null;
        FinishDrag();
        if (dragged)
        {
            // A drag is not a click pick: the viewer stays on whatever
            // it was showing instead of opening the dragged file.
            ClearExplicitPick(drag.Sources);
        }
        if (!dragged)
        {
            // A press-release on the media surface without moving is a
            // click: play/pause. Moving past the drag threshold copies the
            // file instead, so the two never fight. The second click of a
            // double-click (which opens the file) does not toggle again.
            if (drag.CopyOnly)
            {
                var now = DateTimeOffset.UtcNow;
                if (now - lastMediaClick > TimeSpan.FromMilliseconds(400))
                {
                    TogglePreviewPlayback(this, new RoutedEventArgs());
                }
                lastMediaClick = now;
            }
            return;
        }

        args.Handled = true;
        if (target is not null)
        {
            await TransferAsync(drag.Sources, target.Path, target.Kind);
        }
    }

    private void CancelDrag(object sender, PointerRoutedEventArgs args)
    {
        if (!IsActiveDragHost(sender)) return;
        if (marquee?.Pointer.PointerId == args.Pointer.PointerId)
        {
            FinishMarquee();
        }
        if (columnDrag?.Pointer.PointerId == args.Pointer.PointerId)
        {
            FinishColumnDrag();
        }
        if (fileDrag?.Pointer.PointerId == args.Pointer.PointerId)
        {
            FinishDrag();
        }
    }

    private FolderDrop? FindDrop(PointerRoutedEventArgs args, FileDrag drag)
    {
        string[] sources = drag.Sources;
        var destination = FindDropFolder(args.GetCurrentPoint(this).Position, args.GetCurrentPoint(null).Position);
        if (destination is null) return null;

        string folder = destination.Path;
        bool sameDrive = sources.All(source => LocalPaths.Comparer.Equals(Path.GetPathRoot(source), Path.GetPathRoot(folder)));
        bool shift = ModifierDown(Windows.System.VirtualKey.Shift);
        bool copy = drag.CopyOnly || (!shift && (!sameDrive || ModifierDown(Windows.System.VirtualKey.Control)));
        bool valid = sources.All(source => !ContainsPath(source, folder)) &&
            (copy || (sameDrive && sources.Any(source => !LocalPaths.Comparer.Equals(Path.GetDirectoryName(source), folder))));
        return valid ? destination with { Kind = copy ? FileTransferKind.Copy : FileTransferKind.Move } : null;
    }

    private FolderDrop? FindDropFolder(Point position, Point hostPosition)
    {
        if (!BoundsOf(ColumnScroll).Contains(position)) return null;

        foreach (FolderColumn column in panes.Values)
        {
            if (!BoundsOf(column.Card).Contains(position) || HasRequest(column.Navigation)) continue;

            BrowserRow? row = VisualTreeHelper.FindElementsInHostCoordinates(hostPosition, column.List)
                .Select(FindRow).OfType<BrowserRow>().FirstOrDefault();
            if (row is { Entry.IsLink: true, Entry.IsFolder: true }) return null;

            BrowserRow? folderRow = row is { Entry.IsFolder: true } ? row : null;
            return new FolderDrop(column, folderRow, folderRow?.Entry.Path ?? column.Navigation.Path, FileTransferKind.Copy);
        }

        return null;
    }

    private Rect BoundsOf(FrameworkElement element) => element.TransformToVisual(this)
        .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private void UpdateDrop(FolderDrop? target, Point position)
    {
        if (folderDrop != target || DragBadge.Visibility != Visibility.Visible)
        {
            HighlightDropTarget(target);
            bool copy = target?.Kind == FileTransferKind.Copy;
            DragIcon.Glyph = target is null ? "\uE711" : copy ? "\uE8C8" : "\uE72A";
            DragLabel.Text = target is null ? "Can't drop here"
                : $"{(copy ? "Copy" : "Move")} to {FolderName(target.Path)}";
            DragBadge.Visibility = Visibility.Visible;
        }
        Canvas.SetLeft(DragBadge, Math.Clamp(position.X + 16, 0, Math.Max(0, ActualWidth - DragBadge.DesiredSize.Width - 4)));
        Canvas.SetTop(DragBadge, Math.Clamp(position.Y + 16, 0, Math.Max(0, ActualHeight - 35)));
    }

    private void HighlightDropTarget(FolderDrop? target)
    {
        if (folderDrop == target) return;
        ClearDropHighlight();
        folderDrop = target;
        if (target?.Row is { } row)
        {
            row.SetDropTarget(true);
        }
        else if (target is not null)
        {
            target.Column.Card.BorderBrush = (Brush)Resources["DropTargetBrush"];
            target.Column.Heading.Background = (Brush)Resources["ActiveColumnBrush"];
        }
    }

    private void ClearDropHighlight()
    {
        if (folderDrop?.Row is { } row)
        {
            row.SetDropTarget(false);
        }
        else if (folderDrop is { } previous)
        {
            previous.Column.Card.ClearValue(Border.BorderBrushProperty);
            previous.Column.Heading.Background = navigation.Active == previous.Column.Navigation
                ? (Brush)Resources["ActiveColumnBrush"] : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }

    private void FinishDrag()
    {
        if (fileDrag is not { } drag)
        {
            return;
        }

        fileDrag = null;
        drag.Host.ReleasePointerCapture(drag.Pointer);
        HighlightDropTarget(null);
        DragBadge.Visibility = Visibility.Collapsed;
    }

    private sealed record FileDrag(Pointer Pointer, Point Start, string[] Sources, UIElement Host, bool CopyOnly = false)
    {
        public Task<WindowsDragItems>? WindowsItems { get; set; }
    }
    private sealed record FolderDrop(FolderColumn Column, BrowserRow? Row, string Path, FileTransferKind Kind);
}
