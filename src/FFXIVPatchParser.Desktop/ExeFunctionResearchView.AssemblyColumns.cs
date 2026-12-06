using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private (double ContentStart, Rect Bounds)? stickyHeaderLayout;

    private void PositionAssemblyDividers(object? sender, EventArgs e)
    {
        if (!AssemblyRows.IsVisible || !AssemblyColumnDividers.IsLoaded) return;
        var viewport = imageHeaderViewport ??= FindImageHeaderViewport(AssemblyRows);
        if (viewport is not { IsLoaded: true, ActualHeight: > 0 }) return;
        var bounds = AssemblyOverlayBounds(viewport, AssemblyColumnDividers);
        var origin = bounds.TopLeft;
        double first = AssemblyRvaColumn.ActualWidth;
        double contentStart = first + AssemblyMachineCodeColumn.ActualWidth;
        double second = contentStart - (ImageScroller()?.HorizontalOffset ?? 0);
        // 拖动、键盘调整和重置列宽都会触发布局，用实际列宽刷新粘滞标题。
        var headerLayout = (ContentStart: contentStart, Bounds: bounds);
        if (stickyHeaderLayout != headerLayout)
        {
            stickyHeaderLayout = headerLayout;
            QueueImageHeaderUpdate();
        }
        Place(AddressDivider, first, first > 0);
        Place(MachineCodeDivider, second, second > first + MachineCodeDivider.Width);

        void Place(Thumb thumb, double x, bool visible)
        {
            var show = visible && x + thumb.Width / 2 <= bounds.Width ? Visibility.Visible : Visibility.Hidden;
            if (thumb.Visibility != show) thumb.Visibility = show;
            if (show != Visibility.Visible) return;
            double left = origin.X + x - thumb.Width / 2;
            if (Canvas.GetLeft(thumb) != left) Canvas.SetLeft(thumb, left);
            if (Canvas.GetTop(thumb) != origin.Y) Canvas.SetTop(thumb, origin.Y);
            if (thumb.Height != bounds.Height) thumb.Height = bounds.Height;
        }
    }

    private void DragAssemblyDivider(object sender, DragDeltaEventArgs e)
    {
        ResizeAssemblyColumn(sender, e.HorizontalChange);
        e.Handled = true;
    }

    private void AssemblyDividerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right)) return;
        ResizeAssemblyColumn(sender, e.Key == Key.Left ? -4 : 4);
        e.Handled = true;
    }

    private void ResizeAssemblyColumn(object divider, double change)
    {
        DataGridColumn column = divider == AddressDivider ? AssemblyRvaColumn : AssemblyMachineCodeColumn;
        column.Width = Math.Clamp(column.ActualWidth + change, column.MinWidth, column.MaxWidth);
    }

    private void ResetAssemblyWidths(object sender, RoutedEventArgs e)
    {
        initialMachineCodeWidth = null;
        initialAddressWidth = null;
        machineCodeFont = null;
        AssemblyMachineCodeLayoutUpdated(sender, EventArgs.Empty);
    }
}
