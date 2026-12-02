using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

public partial class UldBrowser
{
    private readonly BlackMageHudState blackMageHud = new();
    private static readonly Brush AstralFireBrush = Brushes.DarkOrange;
    private static readonly Brush UmbralIceBrush = Brushes.LightSkyBlue;
    private static readonly Brush PolyglotBrush = Brushes.MediumOrchid;

    private void DrawBlackMageGauge(ActionBarGaugeVisual gauge)
    {
        bool elemental = gauge.Name == "JobHudBLM0";
        uint simple = elemental ? 33u : 15;
        uint normalBackground = elemental ? 26u : 14;
        var nodes = gauge.Main;
        if (!nodes.TryGetValue(gauge.Simple ? simple : 2, out var root) ||
            !nodes.TryGetValue(gauge.Simple ? 2u : simple, out var inactive)) return;
        var state = (blackMageHud.ElementStacks, blackMageHud.UmbralHearts, blackMageHud.Polyglot,
            Progress: (int)(blackMageHud.PolyglotProgress * 100), blackMageHud.AstralSoul, blackMageHud.Paradox);
        if (Equals(gauge.Canvas.Tag, state)) return;
        gauge.Canvas.Tag = state;
        inactive.Canvas.Visibility = Visibility.Hidden;
        foreach (var node in nodes.Values)
        {
            if (ReferenceEquals(node, root) || node.Node.NodeId == 1 || node.Node.ParentId == 0) continue;
            bool resourceBackground = !gauge.Simple && (node.Node.NodeId == normalBackground ||
                elemental && node.Node.NodeId == 24);
            node.Canvas.Visibility = resourceBackground ? Visibility.Visible : Visibility.Hidden;
        }
        RemoveGaugeReadout(root.Canvas);
        var readout = new StackPanel { Tag = GaugeReadout, Width = Math.Max(100, root.Node.W - 20) };
        if (elemental)
        {
            var element = blackMageHud.ElementStacks;
            var title = element switch { < 0 => $"灵极冰 {Math.Abs(element)}", > 0 => $"星极火 {element}", _ => "元素量谱" };
            var elementLine = GaugeText(title);
            elementLine.Foreground = element < 0 ? UmbralIceBrush : element > 0 ? AstralFireBrush : Brushes.LightSteelBlue;
            readout.Children.Add(elementLine);
            readout.Children.Add(BlackMageCounters($"冰针 {blackMageHud.UmbralHearts} / 3", $"通晓 {blackMageHud.Polyglot} / 3"));
            readout.Children.Add(new ProgressBar { Height = 4, Margin = new Thickness(5, 3, 5, 1), Minimum = 0, Maximum = 100,
                Value = state.Progress, Foreground = PolyglotBrush, ToolTip = "通晓蓄积" });
            if (blackMageHud.Paradox) readout.Children.Add(GaugeText("悖论预备"));
        }
        else
        {
            var title = GaugeText($"星极魂 {blackMageHud.AstralSoul} / 6");
            title.Foreground = blackMageHud.AstralSoul == 6 ? AstralFireBrush : Brushes.Gainsboro;
            readout.Children.Add(title);
            readout.Children.Add(new ProgressBar { Height = 4, Margin = new Thickness(5, 3, 5, 1), Minimum = 0, Maximum = 6,
                Value = blackMageHud.AstralSoul, Foreground = AstralFireBrush, ToolTip = "星极魂" });
        }
        Canvas.SetLeft(readout, (root.Node.W - readout.Width) / 2);
        Canvas.SetTop(readout, gauge.Simple ? 0 : elemental ? 56 : 45);
        root.Canvas.Children.Add(readout);
    }

    private static TextBlock BlackMageCounters(string first, string second) => new()
    {
        Text = $"{first}  ·  {second}", FontSize = 12, Foreground = Brushes.Gainsboro,
        TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap
    };
}
