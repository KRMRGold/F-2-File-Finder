using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace F2.App;

public sealed partial class BrowserPane
{
    private Marquee? marquee;

    private FolderColumn? FindDragColumn(object source)
    {
        for (var element = source as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is ScrollBar or ButtonBase)
            {
                return null;
            }
            if (element is ListView list)
            {
                return panes.Values.FirstOrDefault(column => column.List == list);
            }
        }
        return null;
    }

    private void TrackMarquee(PointerRoutedEventArgs args)
    {
        if (marquee is not { } drag || IsTransferring || !panes.ContainsKey(drag.Column.Navigation))
        {
            FinishMarquee();
            return;
        }

        var point = args.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
        {
            FinishMarquee();
            return;
        }
        if (!suppressTap)
        {
            if (Math.Abs(point.Position.X - drag.Start.X) < 6 && Math.Abs(point.Position.Y - drag.Start.Y) < 6)
            {
                return;
            }
            if (!CapturePointer(args.Pointer))
            {
                FinishMarquee();
                return;
            }
            suppressTap = true;
            drag.Column.List.Focus(FocusState.Programmatic);
        }

        Rect bounds = BoundsOf(drag.Column.List);
        Rect visibleColumns = BoundsOf(ColumnScroll);
        bounds.Intersect(visibleColumns);
        var area = new Rect(Math.Min(drag.Start.X, point.Position.X), Math.Min(drag.Start.Y, point.Position.Y),
            Math.Max(1, Math.Abs(drag.Start.X - point.Position.X)), Math.Max(1, Math.Abs(drag.Start.Y - point.Position.Y)));
        area.Intersect(bounds);
        if (area.IsEmpty)
        {
            return;
        }

        Canvas.SetLeft(SelectionBox, area.X);
        Canvas.SetTop(SelectionBox, area.Y);
        SelectionBox.Width = area.Width;
        SelectionBox.Height = area.Height;
        SelectionBox.Visibility = Visibility.Visible;

        var selected = new HashSet<string>(drag.InitialSelection, LocalPaths.Comparer);
        if (drag.Column.List.ItemsPanelRoot is Panel items)
        {
            foreach (var item in items.Children.OfType<ListViewItem>())
            {
                if (item.Content is not BrowserRow row)
                {
                    continue;
                }
                Rect overlap = BoundsOf(item);
                overlap.Intersect(area);
                if (!overlap.IsEmpty && overlap.Width > 0 && overlap.Height > 0)
                {
                    selected.Add(row.Entry.Path);
                }
            }
        }

        if (!navigation.Selected.SetEquals(selected))
        {
            navigation.UpdateSelection(selected, navigation.Selected.ToArray());
            updating = true;
            try
            {
                RestoreSelection(drag.Column.List, drag.Column.Rows);
            }
            finally
            {
                updating = false;
            }
            ScheduleRender();
        }
        args.Handled = true;
    }

    private static BrowserRow? FindFileClickRow(object source)
    {
        for (var element = source as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is FrameworkElement { Name: "FileClickTarget" })
            {
                return FindRow(element);
            }
            if (element is ListViewItem or ListView)
            {
                break;
            }
        }
        return null;
    }

    private void FinishMarquee()
    {
        if (marquee is not { } drag)
        {
            return;
        }
        marquee = null;
        SelectionBox.Visibility = Visibility.Collapsed;
        ReleasePointerCapture(drag.Pointer);
    }

    private sealed record Marquee(FolderColumn Column, Pointer Pointer, Point Start, string[] InitialSelection);
}
