using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private static TextPointer? TryGetAssemblyTextPosition(TextBlock block, Point point)
    {
        if (!block.IsMeasureValid || !block.IsArrangeValid || block.ActualWidth <= 0 || block.ActualHeight <= 0)
            return null;
        if (point.X <= 0) return block.ContentStart;
        if (point.X >= block.ActualWidth) return block.ContentEnd;
        try
        {
            return block.GetPositionFromPoint(point, true);
        }
        catch (ArgumentException)
        {
            // 行回收或着色文本更新后，WPF 有时仍用旧的排版偏移命中新文本。
            // 保留现有选区，等下一次鼠标事件再按当前排版定位字符。
            return null;
        }
    }
}
