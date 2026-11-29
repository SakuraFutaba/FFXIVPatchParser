using System.Windows.Controls;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

internal sealed class DirectoryTreeHeader : Border
{
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.Handled || TemplatedParent is not TreeViewItem { HasItems: true } item) return;

        if (e.ClickCount == 1)
            item.SetCurrentValue(TreeViewItem.IsExpandedProperty, !item.IsExpanded);
        else
            // 首次按下后由 TreeViewItem 处理选中，后续连击跳过其默认的双击展开。
            e.Handled = true;
    }
}
