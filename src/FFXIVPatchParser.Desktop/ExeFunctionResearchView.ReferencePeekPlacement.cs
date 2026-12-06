using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Rendering;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private readonly record struct ReferencePeekAnchor(AssemblyRow? Row = null, int? CppLine = null, FrameworkElement? Element = null);

    private async ValueTask<double> GetReferencePeekTop(ReferencePeekAnchor anchor)
    {
        // 给行下方的来源列表和汇编预览留出空间。
        double preferred = ActualHeight * .40;
        if (anchor.Element is { IsVisible: true } element) return BottomOf(element);

        if (anchor.CppLine is int line && line >= 0 && CppEditor.IsVisible && line < CppEditor.Document.LineCount)
        {
            var view = CppEditor.TextArea.TextView;
            double visualBottom = view.GetVisualPosition(new TextViewPosition(line + 1, 1), VisualYPosition.LineBottom).Y;
            double origin = view.TranslatePoint(default, this).Y;
            double bottom = origin + visualBottom - view.VerticalOffset;
            if (bottom > preferred || bottom < origin + view.DefaultLineHeight)
            {
                CppEditor.ScrollToVerticalOffset(Math.Max(0, origin + visualBottom - preferred));
                await Dispatcher.Yield(DispatcherPriority.Loaded);
            }
            return Math.Clamp(origin + visualBottom - view.VerticalOffset, 0, ActualHeight);
        }

        if (anchor.Row is not { } row || !AssemblyRows.IsVisible || ImageScroller() is not { } scroll) return preferred;
        int rowIndex = imageRows != null ? row.ImageIndex : AssemblyRows.Items.IndexOf(row);
        if (rowIndex < 0) return preferred;
        double gridTop = (imageHeaderViewport as FrameworkElement ?? AssemblyRows).TranslatePoint(default, this).Y;
        double rowHeight = AssemblyRows.RowHeight;
        double bottomEstimate = gridTop + (rowIndex + 1 - scroll.VerticalOffset) * rowHeight;
        if (bottomEstimate > preferred || bottomEstimate < gridTop + rowHeight)
        {
            double precedingRows = Math.Max(0, Math.Floor((preferred - gridTop) / rowHeight) - 1);
            scroll.ScrollToVerticalOffset(Math.Max(0, rowIndex - precedingRows));
            await Dispatcher.Yield(DispatcherPriority.Loaded);
        }
        return AssemblyRows.ItemContainerGenerator.ContainerFromIndex(rowIndex) is DataGridRow { IsVisible: true } container
            ? BottomOf(container)
            : Math.Clamp(gridTop + (rowIndex + 1 - scroll.VerticalOffset) * rowHeight, 0, ActualHeight);

        double BottomOf(FrameworkElement control) =>
            Math.Clamp(control.TranslatePoint(new Point(0, control.ActualHeight), this).Y, 0, ActualHeight);
    }
}
