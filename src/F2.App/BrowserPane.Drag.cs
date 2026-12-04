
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

    private void WireFileDrag()
    {
        AddHandler(PointerPressedEvent, new PointerEventHandler(PrepareDrag), handledEventsToo: true);
        AddHandler(PointerMovedEvent, new PointerEventHandler(TrackDrag), handledEventsToo: true);
        AddHandler(PointerReleasedEvent, new PointerEventHandler(DropFiles), handledEventsToo: true);
        AddHandler(PointerCanceledEvent, new PointerEventHandler(CancelDrag), handledEventsToo: true);
        PointerCaptureLost += (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, this))
            {
                CancelDrag(this, args);
            }
        };
    }

    private void PrepareDrag(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType != PointerDeviceType.Mouse)
        {
            suppressTap = false;
            return;
        }

        FinishDrag();
        suppressTap = false;
        var point = args.GetCurrentPoint(this);
        if (IsTransferring || navigationRequests.Count > 0 || !point.Properties.IsLeftButtonPressed ||
            FindRow(args.OriginalSource) is not { Entry.IsLink: false } row ||
            navigation.Active is not { } active || !panes.TryGetValue(active, out var column))
        {
            return;
        }

        BrowserEntry[] entries = column.Rows.Contains(row) && navigation.Selected.Contains(row.Entry.Path)
            ? SelectedEntries(column) : [row.Entry];
        if (entries.Any(entry => entry.IsLink))
        {
            return;
        }
        string[] sources = entries.Select(entry => entry.Path).ToArray();
        fileDrag = new FileDrag(args.Pointer, point.Position, sources);
    }

    private void TrackDrag(object sender, PointerRoutedEventArgs args)
    {
        if (columnDrag?.Pointer.PointerId == args.Pointer.PointerId)
        {
            TrackColumnDrag(args);
            return;
        }
        if (fileDrag is not { } drag || drag.Pointer.PointerId != args.Pointer.PointerId)
        {
            return;
        }

        var point = args.GetCurrentPoint(this);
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

            suppressTap = true;
            CapturePointer(args.Pointer);
        }

        UpdateDrop(FindDrop(args, drag.Sources), point.Position);
        args.Handled = true;
    }

    private async void DropFiles(object sender, PointerRoutedEventArgs args)
    {
        if (columnDrag?.Pointer.PointerId == args.Pointer.PointerId)
        {
            DropColumn(args);
            return;
        }
        if (fileDrag is not { } drag || drag.Pointer.PointerId != args.Pointer.PointerId)
        {
            return;
        }

        bool dragged = suppressTap;
        FolderDrop? target = dragged ? FindDrop(args, drag.Sources) : null;
        FinishDrag();
        if (!dragged)
        {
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
        if (columnDrag?.Pointer.PointerId == args.Pointer.PointerId)
        {
            FinishColumnDrag();
        }
        if (fileDrag?.Pointer.PointerId == args.Pointer.PointerId)
        {
            FinishDrag();
        }
    }

    private FolderDrop? FindDrop(PointerRoutedEventArgs args, string[] sources)
    {
        Point position = args.GetCurrentPoint(this).Position;
        if (!BoundsOf(ColumnScroll).Contains(position))
        {
            return null;
        }

        foreach (FolderColumn column in panes.Values)
        {
            if (!BoundsOf(column.Card).Contains(position))
            {
                continue;
            }

            BrowserRow? row = VisualTreeHelper.FindElementsInHostCoordinates(
                    args.GetCurrentPoint(null).Position, column.List)
                .Select(FindRow).OfType<BrowserRow>().FirstOrDefault();
            if (row is { Entry.IsLink: true, Entry.IsFolder: true })
            {
                return null;
            }
            BrowserRow? folderRow = row is { Entry.IsFolder: true } ? row : null;
            string folder = folderRow?.Entry.Path ?? column.Navigation.Path;
            bool sameDrive = sources.All(source => LocalPaths.Comparer.Equals(Path.GetPathRoot(source), Path.GetPathRoot(folder)));
            bool shift = ModifierDown(Windows.System.VirtualKey.Shift);
            bool copy = !shift && (!sameDrive || ModifierDown(Windows.System.VirtualKey.Control));
            bool valid = sources.All(source => !ContainsPath(source, folder)) &&
                (copy || (sameDrive && sources.Any(source => !LocalPaths.Comparer.Equals(Path.GetDirectoryName(source), folder))));
            return valid ? new FolderDrop(column, folderRow, folder, copy ? FileTransferKind.Copy : FileTransferKind.Move) : null;
        }

        return null;
    }

    private Rect BoundsOf(FrameworkElement element) => element.TransformToVisual(this)
        .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private void UpdateDrop(FolderDrop? target, Point position)
    {
        if (folderDrop != target || DragBadge.Visibility != Visibility.Visible)
        {
            ClearDropHighlight();
            folderDrop = target;
            if (target?.Row is { } row)
            {
                row.SetDropTarget(true);
            }
            else if (target is not null)
            {
                var accent = (Brush)Resources["DropTargetBrush"];
                target.Column.Card.BorderBrush = accent;
                target.Column.Heading.Background = (Brush)Resources["ActiveColumnBrush"];
            }

            bool copy = target?.Kind == FileTransferKind.Copy;
            DragIcon.Glyph = target is null ? "\uE711" : copy ? "\uE8C8" : "\uE72A";
            DragLabel.Text = target is null ? "Can't drop here"
                : $"{(copy ? "Copy" : "Move")} to {FolderName(target.Path)}";
            DragBadge.Visibility = Visibility.Visible;
        }
        Canvas.SetLeft(DragBadge, Math.Clamp(position.X + 16, 0, Math.Max(0, ActualWidth - DragBadge.DesiredSize.Width - 4)));
        Canvas.SetTop(DragBadge, Math.Clamp(position.Y + 16, 0, Math.Max(0, ActualHeight - 35)));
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
        ReleasePointerCapture(drag.Pointer);
        ClearDropHighlight();
        folderDrop = null;
        DragBadge.Visibility = Visibility.Collapsed;
    }

    private sealed record FileDrag(Pointer Pointer, Point Start, string[] Sources);
    private sealed record FolderDrop(FolderColumn Column, BrowserRow? Row, string Path, FileTransferKind Kind);
}
