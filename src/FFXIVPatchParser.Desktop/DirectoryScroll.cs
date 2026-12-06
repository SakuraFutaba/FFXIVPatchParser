using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

internal static class DirectoryScroll
{
    internal static void Reveal(ListBox list, object item) => Reveal(list, item, list.ScrollIntoView);
    internal static void Reveal(DataGrid grid, object item) => Reveal(grid, item, grid.ScrollIntoView);

    private static void Reveal(Selector control, object item, Action<object> show)
    {
        if (!control.IsVisible || !Equals(control.SelectedItem, item)) return;
        _ = control.Dispatcher.InvokeAsync(() =>
        {
            if (!control.IsVisible || !Equals(control.SelectedItem, item)) return;
            if (FindScroller(control) is { ViewportHeight: > 0, CanContentScroll: true } scroll &&
                VirtualizingPanel.GetScrollUnit(control) == ScrollUnit.Item)
            {
                double context = Math.Clamp(Math.Floor(scroll.ViewportHeight / 5), 0, 3);
                scroll.ScrollToVerticalOffset(Math.Max(0, control.SelectedIndex - context));
                return;
            }
            show(item);
            _ = control.Dispatcher.InvokeAsync(() =>
            {
                if (control.IsVisible && Equals(control.SelectedItem, item) &&
                    control.ItemContainerGenerator.ContainerFromIndex(control.SelectedIndex) is FrameworkElement row &&
                    FindScroller(control) is { } pixelScroll)
                    AlignPixelRow(row, pixelScroll);
            }, DispatcherPriority.Loaded);
        }, DispatcherPriority.Loaded);
    }

    internal static void RevealTreeItem(TreeView tree, TreeViewItem item)
    {
        item.ApplyTemplate();
        var header = item.Template?.FindName("HeaderBorder", item) as FrameworkElement ??
            item.Template?.FindName("PART_Header", item) as FrameworkElement ?? item;
        header.BringIntoView();
        var target = item.Header;
        _ = tree.Dispatcher.InvokeAsync(() =>
        {
            if (!tree.IsVisible || !item.IsSelected || !ReferenceEquals(item.Header, target) ||
                FindScroller(tree) is not { } scroll) return;
            double pinnedHeight = 0;
            if (TreeStickyScroll.GetEnabled(tree))
                for (var parent = ItemsControl.ItemsControlFromItemContainer(item) as TreeViewItem; parent != null;
                    parent = ItemsControl.ItemsControlFromItemContainer(parent) as TreeViewItem)
                    pinnedHeight += (parent.Template?.FindName("HeaderBorder", parent) as FrameworkElement)?.ActualHeight ?? header.ActualHeight;
            AlignPixelRow(header, scroll, pinnedHeight);
        }, DispatcherPriority.Loaded);
    }

    private static void AlignPixelRow(FrameworkElement row, ScrollViewer scroll, double pinnedHeight = 0)
    {
        if (row.ActualHeight <= 0 || scroll.ViewportHeight <= 0 ||
            scroll.Template?.FindName("PART_ScrollContentPresenter", scroll) is not ScrollContentPresenter viewport ||
            !viewport.IsAncestorOf(row)) return;
        double context = Math.Min(Math.Max(0, viewport.ActualHeight - row.ActualHeight),
            Math.Max(pinnedHeight, Math.Min(viewport.ActualHeight / 5, row.ActualHeight * 3)));
        double offset = scroll.VerticalOffset + row.TranslatePoint(default, viewport).Y - context;
        scroll.ScrollToVerticalOffset(Math.Clamp(offset, 0, scroll.ScrollableHeight));
    }

    private static ScrollViewer? FindScroller(Control control) =>
        control.Template?.FindName("PART_ScrollViewer", control) as ScrollViewer ??
        control.Template?.FindName("DG_ScrollViewer", control) as ScrollViewer ??
        FindChildScroller(control);

    private static ScrollViewer? FindChildScroller(DependencyObject root)
    {
        if (root is ScrollViewer scroll) return scroll;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindChildScroller(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }
}
