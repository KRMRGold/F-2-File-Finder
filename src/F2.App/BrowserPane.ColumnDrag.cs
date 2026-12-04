using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace F2.App;

public sealed partial class BrowserPane
{
    private ColumnDrag? columnDrag;
    private bool suppressHeaderClick;

    private void PrepareColumnDrag(FolderColumn column, PointerRoutedEventArgs args)
    {
        FinishColumnDrag();
        var point = args.GetCurrentPoint(this);
        if (!IsTransferring && navigation.Columns.Count > 1 &&
            args.Pointer.PointerDeviceType == PointerDeviceType.Mouse && point.Properties.IsLeftButtonPressed)
        {
            columnDrag = new ColumnDrag(column, args.Pointer, point.Position.X);
        }
    }

    private void TrackColumnDrag(PointerRoutedEventArgs args)
    {
        ColumnDrag drag = columnDrag!;
        var point = args.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
        {
            FinishColumnDrag();
            return;
        }
        if (!suppressHeaderClick)
        {
            if (Math.Abs(point.Position.X - drag.StartX) < 6)
            {
                return;
            }
            suppressHeaderClick = true;
            CapturePointer(args.Pointer);
            drag.Column.Card.Opacity = 0.55;
        }

        var target = ColumnDropAt(point.Position, drag.Column);
        ColumnDropLine.Visibility = target is null ? Visibility.Collapsed : Visibility.Visible;
        if (target is { } drop)
        {
            Rect viewport = BoundsOf(ColumnScroll);
            Canvas.SetLeft(ColumnDropLine, Math.Clamp(drop.Edge - 1, viewport.Left, Math.Max(viewport.Left, viewport.Right - 3)));
            Canvas.SetTop(ColumnDropLine, viewport.Top + 2);
            ColumnDropLine.Height = Math.Max(0, viewport.Height - 9);
        }
        args.Handled = true;
    }

    private void DropColumn(PointerRoutedEventArgs args)
    {
        ColumnDrag drag = columnDrag!;
        bool started = suppressHeaderClick;
        var target = started ? ColumnDropAt(args.GetCurrentPoint(this).Position, drag.Column) : null;
        FinishColumnDrag();
        if (!started)
        {
            return;
        }

        args.Handled = true;
        if (target is { } drop && !IsTransferring && navigation.Reorder(drag.Column.Navigation, drop.Index))
        {
            ColumnStrip.Children.Remove(drag.Column.Panel);
            ColumnStrip.Children.Insert(drop.Index, drag.Column.Panel);
            Render();
        }
    }

    private (int Index, double Edge)? ColumnDropAt(Point position, FolderColumn source)
    {
        if (!BoundsOf(ColumnScroll).Contains(position))
        {
            return null;
        }

        int index = 0;
        double edge = 0;
        foreach (var state in navigation.Columns)
        {
            var column = panes[state];
            if (column == source)
            {
                continue;
            }
            Rect bounds = BoundsOf(column.Panel);
            if (position.X < bounds.Left + bounds.Width / 2)
            {
                return (index, bounds.Left - 2);
            }
            edge = bounds.Right + 2;
            index++;
        }
        return (index, edge);
    }

    private void FinishColumnDrag()
    {
        if (columnDrag is { } drag)
        {
            columnDrag = null;
            ReleasePointerCapture(drag.Pointer);
            drag.Column.Card.Opacity = 1;
            ColumnDropLine.Visibility = Visibility.Collapsed;
            if (suppressHeaderClick)
            {
                DispatcherQueue.TryEnqueue(() => suppressHeaderClick = false);
            }
        }
    }

    private sealed record ColumnDrag(FolderColumn Column, Pointer Pointer, double StartX);
}
