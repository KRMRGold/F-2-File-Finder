using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace F2.App;

public sealed partial class BrowserPane
{
    private GitSelectionDrag? gitSelectionDrag;
    private DispatcherQueueTimer? gitSelectionScroll;

    private sealed class GitSelectionDrag(Pointer pointer, double start, int index, bool select)
    {
        public Pointer Pointer { get; } = pointer;
        public double Start { get; } = start;
        public int Last { get; set; } = index;
        public bool Select { get; } = select;
        public bool Captured { get; set; }
        public double Y { get; set; }
    }

    private void WireGitSelectionDrag()
    {
        var list = GitOverviewList;
        list.AddHandler(PointerPressedEvent, new PointerEventHandler(StartGitSelection), true);
        list.AddHandler(PointerMovedEvent, new PointerEventHandler(MoveGitSelection), true);
        list.AddHandler(PointerReleasedEvent, new PointerEventHandler(ReleaseGitSelection), true);
        list.AddHandler(PointerCanceledEvent, new PointerEventHandler((_, args) =>
        {
            if (gitSelectionDrag?.Pointer.PointerId == args.Pointer.PointerId) EndGitSelectionDrag();
        }), true);
        list.PointerCaptureLost += (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, list) && gitSelectionDrag?.Pointer.PointerId == args.Pointer.PointerId)
                EndGitSelectionDrag();
        };
        list.Unloaded += (_, _) => EndGitSelectionDrag();
    }

    private void StartGitSelection(object sender, PointerRoutedEventArgs args)
    {
        if (!CanUseOverview || confirmingOverviewSync || args.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        var point = args.GetCurrentPoint(GitOverviewList);
        if (!point.Properties.IsLeftButtonPressed) return;
        EndGitSelectionDrag();
        for (var node = args.OriginalSource as DependencyObject; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ButtonBase or ScrollBar or ListView) return;
            if (node is not ListViewItem item) continue;
            int index = GitOverviewList.IndexFromContainer(item);
            if (index >= 0) gitSelectionDrag = new(args.Pointer, point.Position.Y, index, !item.IsSelected);
            return;
        }
    }

    private void MoveGitSelection(object sender, PointerRoutedEventArgs args)
    {
        if (gitSelectionDrag is not { } drag || args.Pointer.PointerId != drag.Pointer.PointerId) return;
        var point = args.GetCurrentPoint(GitOverviewList);
        if (!point.Properties.IsLeftButtonPressed || !CanUseOverview)
        {
            EndGitSelectionDrag();
            return;
        }
        drag.Y = point.Position.Y;
        if (!drag.Captured)
        {
            // Leave taps and double-clicks to the list until vertical motion is intentional.
            if (Math.Abs(drag.Y - drag.Start) < 5) return;
            if (!GitOverviewList.CapturePointer(args.Pointer))
            {
                EndGitSelectionDrag();
                return;
            }
            drag.Captured = true;
        }
        args.Handled = true;
        PaintGitRows(drag);
        if (drag.Y > 12 && drag.Y < GitOverviewList.ActualHeight - 12)
        {
            gitSelectionScroll?.Stop();
            return;
        }
        if (gitSelectionScroll is null)
        {
            gitSelectionScroll = DispatcherQueue.CreateTimer();
            gitSelectionScroll.Interval = TimeSpan.FromMilliseconds(100);
            gitSelectionScroll.Tick += (_, _) => ScrollGitSelection();
        }
        if (!gitSelectionScroll.IsRunning) gitSelectionScroll.Start();
    }

    private void PaintGitRows(GitSelectionDrag drag)
    {
        var list = GitOverviewList;
        if (list.ItemsPanelRoot is not Panel panel) return;
        double y = Math.Clamp(drag.Y, 0, Math.Max(0, list.ActualHeight - 1));
        foreach (var item in panel.Children.OfType<ListViewItem>())
        {
            double top = item.TransformToVisual(list).TransformPoint(new Point()).Y;
            if (y < top || y >= top + item.ActualHeight) continue;
            int target = list.IndexFromContainer(item);
            if (target < 0) continue;
            // Include intermediate rows even if the mouse moved faster than pointer events.
            for (int i = Math.Min(drag.Last, target); i <= Math.Max(drag.Last, target); i++)
            {
                var row = list.Items[i];
                if (!drag.Select && list.SelectedItems.Contains(row)) list.SelectedItems.Remove(row);
                else if (drag.Select && !list.SelectedItems.Contains(row)) list.SelectedItems.Add(row);
            }
            drag.Last = target;
            break;
        }
    }

    private void ScrollGitSelection()
    {
        if (gitSelectionDrag is not { Captured: true } drag || !CanUseOverview ||
            GitOverviewList.ActualHeight < 1)
        {
            EndGitSelectionDrag();
            return;
        }
        PaintGitRows(drag);
        int next = drag.Last + (drag.Y <= 12 ? -1 : 1);
        if (next >= 0 && next < GitOverviewList.Items.Count)
            GitOverviewList.ScrollIntoView(GitOverviewList.Items[next]);
    }

    private void ReleaseGitSelection(object sender, PointerRoutedEventArgs args)
    {
        if (gitSelectionDrag is not { } drag || drag.Pointer.PointerId != args.Pointer.PointerId) return;
        if (drag.Captured)
        {
            args.Handled = true;
            if (CanUseOverview)
            {
                drag.Y = args.GetCurrentPoint(GitOverviewList).Position.Y;
                PaintGitRows(drag);
            }
        }
        EndGitSelectionDrag();
    }

    private void EndGitSelectionDrag()
    {
        var drag = gitSelectionDrag;
        gitSelectionDrag = null;
        gitSelectionScroll?.Stop();
        if (drag is { Captured: true }) GitOverviewList.ReleasePointerCapture(drag.Pointer);
    }
}
