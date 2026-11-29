using System.Windows;
using System.Windows.Controls;

namespace FFXIVPatchParser.Desktop;

public partial class MainWindow
{
    private FrameworkElement? directoryModeContent;
    private Thickness directoryModeContentMargin;

    private void ApplyDirectoryModeSpacing(FrameworkElement? pane, Grid? layout, bool hasModes, double topGap)
    {
        var content = layout != null ? pane : null;
        while (content != null && !ReferenceEquals(content.Parent, layout))
            content = content.Parent as FrameworkElement;

        if (!ReferenceEquals(directoryModeContent, content))
        {
            if (directoryModeContent != null) directoryModeContent.Margin = directoryModeContentMargin;
            directoryModeContent = content;
            if (content != null) directoryModeContentMargin = content.Margin;
        }
        if (content == null) return;

        var margin = directoryModeContentMargin;
        margin.Top = hasModes ? DirectoryModes.Height + topGap + 4 : topGap;
        content.Margin = margin;
    }
}
