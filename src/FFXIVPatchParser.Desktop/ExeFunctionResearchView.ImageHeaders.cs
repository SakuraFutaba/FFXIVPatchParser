using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private DispatcherOperation? imageHeaderUpdate;
    private ScrollContentPresenter? imageHeaderViewport;
    private readonly RectangleGeometry imageHeaderClip = new();
    private int stickySectionSource = -1, stickyFunctionSource = -1;
    private Run? stickyFunctionHover;

    private void SetStickyFunctionHover(Run? run)
    {
        if (ReferenceEquals(stickyFunctionHover, run)) return;
        stickyFunctionHover?.ClearValue(TextElement.BackgroundProperty);
        stickyFunctionHover = run;
        if (run != null) run.Background = CodeEditorPalette.Hover;
    }

    private void QueueImageHeaderUpdate()
    {
        if (imageHeaderUpdate is { Status: DispatcherOperationStatus.Pending }) return;
        imageHeaderUpdate = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RefreshImageHeaders);
    }

    private void ImageStickyHeadersSizeChanged(object sender, SizeChangedEventArgs e) => QueueImageHeaderUpdate();

    private void ImageStickyHeaderMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (imageHeaderViewport is not { } viewport) return;
        var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = Mouse.MouseWheelEvent };
        viewport.RaiseEvent(forwarded);
        e.Handled = forwarded.Handled;
    }

    private void ImageRowFoldClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AssemblyRow row }) ToggleImageRegion(row.SourceImageIndex);
        e.Handled = true;
    }

    private void ImageStickyFoldClicked(object sender, RoutedEventArgs e)
    {
        int header = ReferenceEquals(sender, ImageStickySectionFold) ? stickySectionSource : stickyFunctionSource;
        if (header >= 0) ToggleImageRegion(header);
        e.Handled = true;
    }

    private void ImageStickyHeaderClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || AssemblySyntaxText.IsLocationLink(e.OriginalSource) ||
            e.OriginalSource is DependencyObject hit &&
            SqPackBrowser.FindAncestor<Button>(hit) != null) return;
        int header = ReferenceEquals(sender, ImageStickySection) ? stickySectionSource : stickyFunctionSource;
        if (imageListing?.TryGetFoldRegion(header) is not { } region) return;
        OpenImageLocation(new(region.Rva) { SectionHeader = region.IsSection, Alignment = ImageAlignment.Header });
        e.Handled = true;
    }

    private void RefreshImageHeaders()
    {
        if (imageRows is not { Count: > 0 } rows || imageListing is not { } listing || !AssemblyRows.IsVisible)
        {
            HideImageHeaders();
            return;
        }
        if (imageHeaderViewport is not { IsLoaded: true })
            imageHeaderViewport = FindImageHeaderViewport(AssemblyRows);
        if (imageHeaderViewport is not { ActualHeight: > 0, ActualWidth: > 0 } viewport)
        {
            HideImageHeaders();
            return;
        }

        var bounds = AssemblyOverlayBounds(viewport, ImageStickyHeaders);
        Point origin = bounds.TopLeft;
        double rowHeight = AssemblyRows.RowHeight;
        imageHeaderClip.Rect = bounds;
        if (ImageStickyHeaders.Clip != imageHeaderClip) ImageStickyHeaders.Clip = imageHeaderClip;
        int first = Math.Clamp(imageTopRow, 0, rows.Count - 1);
        int firstSource = rows.SourceIndexAt(first);

        var section = listing.FindSectionHeaderAtOrBefore(firstSource);
        bool sectionSticky = section is { } currentSection &&
            (firstSource < currentSection.EndRowExclusive || currentSection.NextHeaderRow != null) &&
            RowTop(currentSection.HeaderRow) < origin.Y - 0.5;
        double sectionTop = sectionSticky ? PushTop(section!.Value, origin.Y) : origin.Y;
        stickySectionSource = DisplayHeader(sectionSticky ? section : null, ImageStickySection, ImageStickySectionFold,
            ImageStickySectionName, sectionTop);

        // A function sticks immediately below the section. The next visible declaration pushes it away.
        int functionProbe = Math.Min(first + (sectionSticky ? 1 : 0), rows.Count - 1);
        var function = listing.FindFunctionHeaderAtOrBefore(rows.SourceIndexAt(functionProbe));
        double functionAnchor = sectionSticky ? sectionTop + rowHeight : origin.Y;
        bool functionSticky = function is { } currentFunction &&
            (!sectionSticky || currentSectionContains(currentFunction.HeaderRow)) &&
            RowTop(currentFunction.HeaderRow) < functionAnchor - 0.5;
        stickyFunctionSource = DisplayHeader(functionSticky ? function : null, ImageStickyFunction, ImageStickyFunctionFold,
            ImageStickyFunctionName, functionSticky ? PushTop(function!.Value, functionAnchor) : functionAnchor);

        bool currentSectionContains(int header) => section is { } region &&
            header >= region.HeaderRow && header < region.EndRowExclusive;

        double RowTop(int sourceRow)
        {
            int visible = rows.VisibleIndexOf(sourceRow);
            if (visible < 0) return double.PositiveInfinity;
            return AssemblyRows.ItemContainerGenerator.ContainerFromIndex(visible) is DataGridRow { IsLoaded: true } row
                ? row.TranslatePoint(default, ImageStickyHeaders).Y
                : origin.Y + (visible - first) * rowHeight;
        }

        double PushTop(ClientImageFoldRegion region, double anchor) => region.NextHeaderRow is int next
            ? Math.Min(anchor, RowTop(next) - rowHeight)
            : anchor;

        int DisplayHeader(ClientImageFoldRegion? region, Border panel, Button fold, AssemblySyntaxText label, double top)
        {
            if (region is not { } active)
            {
                panel.Visibility = Visibility.Collapsed;
                return -1;
            }
            var marker = rows.RowAt(rows.VisibleIndexOf(active.HeaderRow));
            label.DataContext = marker;
            if (!ReferenceEquals(label.Segments, marker.DecimalInstruction)) label.Segments = marker.DecimalInstruction;
            if (fold.Tag is not bool collapsed || collapsed != marker.IsImageRegionCollapsed)
                fold.Tag = marker.IsImageRegionCollapsed;
            double contentX = AssemblyRvaColumn.ActualWidth + AssemblyMachineCodeColumn.ActualWidth + 5;
            label.Margin = new(Math.Max(0, contentX - fold.Width - fold.Margin.Left), 0, 5, 0);
            Canvas.SetLeft(panel, origin.X);
            Canvas.SetTop(panel, top);
            panel.Width = bounds.Width;
            panel.Height = rowHeight;
            panel.Visibility = Visibility.Visible;
            return active.HeaderRow;
        }
    }

    private Rect AssemblyOverlayBounds(ScrollContentPresenter viewport, FrameworkElement overlay)
    {
        var bounds = new Rect(viewport.TranslatePoint(default, overlay), viewport.RenderSize);
        if (ImageScroller() is not { } scroll) return bounds;
        // 浮动滚动条通过负边距叠在内容视口上，用控件实际位置保留拖动和翻页区域。
        if (scroll.Template.FindName("PART_VerticalScrollBar", scroll) is ScrollBar { IsVisible: true, ActualWidth: > 0 } vertical)
            bounds.Width = Math.Clamp(vertical.TranslatePoint(default, overlay).X - bounds.X, 0, bounds.Width);
        if (scroll.Template.FindName("PART_HorizontalScrollBar", scroll) is ScrollBar { IsVisible: true, ActualHeight: > 0 } horizontal)
            bounds.Height = Math.Clamp(horizontal.TranslatePoint(default, overlay).Y - bounds.Y, 0, bounds.Height);
        return bounds;
    }

    private void HideImageHeaders()
    {
        ImageStickySection.Visibility = ImageStickyFunction.Visibility = Visibility.Collapsed;
        stickySectionSource = stickyFunctionSource = -1;
    }

    private static ScrollContentPresenter? FindImageHeaderViewport(DependencyObject root)
    {
        if (root is ScrollContentPresenter presenter) return presenter;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindImageHeaderViewport(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }
}
