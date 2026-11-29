using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace FFXIVPatchParser.Desktop;

internal sealed class TableFilterHeader : Button
{
    private const double IndicatorWidth = 8;
    private const double IndicatorSpacing = 4;
    private const double RightPadding = 2;

    private readonly string detail;
    private readonly Path chevron;
    private readonly Ellipse dot;

    public string Title { get; }
    public Thickness SortAreaMargin { get; } = new(0, 0, IndicatorWidth + IndicatorSpacing + RightPadding, 0);

    public TableFilterHeader(string title, string detail)
    {
        Title = title;
        this.detail = detail;
        SetResourceReference(StyleProperty, typeof(Button));
        AutomationProperties.SetName(this, title);
        Padding = new Thickness(0, 2, RightPadding, 2);
        Margin = new Thickness(0);
        BorderThickness = new Thickness(0);
        BorderBrush = Brushes.Transparent;

        chevron = new Path();
        chevron.SetResourceReference(StyleProperty, "ChevronIcon");
        chevron.SetResourceReference(Path.DataProperty, "ChevronDown");
        dot = new Ellipse { Width = 6, Height = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, "Accent");
        var indicator = new Grid { Width = IndicatorWidth, Margin = new Thickness(IndicatorSpacing, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        indicator.Children.Add(chevron);
        indicator.Children.Add(dot);
        DockPanel.SetDock(indicator, Dock.Right);
        var heading = new DockPanel();
        heading.Children.Add(indicator);
        heading.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
        Content = heading;

        SetFilter(null);
    }

    public void SetFilter(string? term)
    {
        var filtered = !string.IsNullOrEmpty(term);
        chevron.Visibility = filtered ? Visibility.Collapsed : Visibility.Visible;
        dot.Visibility = filtered ? Visibility.Visible : Visibility.Collapsed;
        Background = filtered ? Brushes.AliceBlue : Brushes.Transparent;
        ToolTip = filtered ? $"{detail} · 筛选：{term}" : $"{detail} · 点击筛选";
    }
}
