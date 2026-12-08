using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FFXIVPatchParser.Desktop;

internal static class ActionDetailCard
{
    private static readonly Brush Surface = FrozenBrush(0x1b2837);
    private static readonly Brush Ink = FrozenBrush(0xf5f8fc);
    private static readonly Brush Secondary = FrozenBrush(0xb9cadd);
    private static readonly Brush Line = FrozenBrush(0x40556a);
    private static readonly Brush Link = FrozenBrush(0x9ed6ff);

    private static Brush FrozenBrush(uint rgb)
    {
        var result = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        result.Freeze();
        return result;
    }

    internal static BitmapSource? ReadIcon(LocalGameSource game, uint id) =>
        id > 0 && game.ReadCreatorIcon(id) is { } texture ? SqPackBrowser.CreateBitmap(texture) : null;

    internal static Border CreateMissing(GameActionDetailKind kind, uint id)
    {
        string title = kind switch
        {
            GameActionDetailKind.Action => "技能", GameActionDetailKind.Status => "状态",
            GameActionDetailKind.Trait => "特性", _ => "职业"
        };
        var detail = new GameActionDetail(kind, id, title, 0, "当前构建无可显示资料", 0, null,
            null, null, null, null, [], false);
        return Create(detail, null, compact: true, keyLabel: $"#{id}");
    }

    internal static Border Create(GameActionDetail detail, FrameworkElement? icon, bool compact = false, string? keyLabel = null,
        Action<GameActionDetailReference>? navigate = null, BitmapSource? unlockJobIcon = null, bool showFullDescription = false)
    {
        var body = new StackPanel();
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
        if (icon != null)
        {
            icon.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(icon, Dock.Left);
            heading.Children.Add(icon);
        }
        if (keyLabel is { Length: > 0 })
        {
            var key = new Border
            {
                Background = Line, CornerRadius = new CornerRadius(4), Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(5, 2, 5, 2),
                Child = new TextBlock { Text = keyLabel, Foreground = Ink }
            };
            DockPanel.SetDock(key, Dock.Right);
            heading.Children.Add(key);
        }
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock { Text = detail.Name, FontSize = compact ? 16 : 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        title.Children.Add(new TextBlock { Text = compact ? detail.Category : $"{detail.Category}  ·  #{detail.Id}", Foreground = Secondary });
        heading.Children.Add(title);
        body.Children.Add(heading);
        var reach = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 6) };
        var distance = detail.Range is { } range ? $"{range} 米" : detail.UsesMainHandRange ? "由主手武器决定" : null;
        if (distance != null) reach.Children.Add(ValueLine("距离", distance));
        if (detail.Radius is { } radius) reach.Children.Add(ValueLine("范围", $"{radius} 米"));
        if (reach.Children.Count > 0) body.Children.Add(reach);

        var fields = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 7) };
        if (detail.CastSeconds is { } cast) Metric("咏唱时间", cast == 0 ? "即时" : $"{cast:0.00} 秒");
        if (detail.RecastSeconds is { } recast) Metric("复唱时间", $"{recast:0.00} 秒");
        if (detail.MaxCharges is { } charges) Metric("最大充能", charges.ToString(CultureInfo.CurrentCulture));
        if (fields.Children.Count > 0) body.Children.Add(fields);
        if (fields.Children.Count > 0 || reach.Children.Count > 0)
            body.Children.Add(new Border { Height = 1, Background = Line, Margin = new Thickness(0, 0, 0, 8) });
        if (detail.Description.Count > 0)
        {
            var description = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = compact ? 18 : 20 };
            int remaining = compact && !showFullDescription ? 350 : int.MaxValue;
            foreach (var segment in detail.Description)
            {
                if (remaining == 0)
                {
                    description.Inlines.Add(new Run("…") { Foreground = Secondary });
                    break;
                }
                int count = Math.Min(segment.Text.Length, remaining);
                if (count < segment.Text.Length && count > 0 && char.IsHighSurrogate(segment.Text[count - 1])) count--;
                var run = new Run(segment.Text[..count]);
                if (segment.Rgba is uint rgba)
                    run.Foreground = new SolidColorBrush(Color.FromArgb((byte)rgba, (byte)(rgba >> 24), (byte)(rgba >> 16), (byte)(rgba >> 8)));
                description.Inlines.Add(run);
                remaining -= count;
                if (count < segment.Text.Length)
                {
                    description.Inlines.Add(new Run("…") { Foreground = Secondary });
                    break;
                }
            }
            body.Children.Add(description);
        }
        var footer = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        if (detail.ComboAction is { } combo) Reference("连击前置", combo);
        if (detail.RequiredStatus is { } status) Reference("关联状态", status);
        if (detail.Level > 0) footer.Children.Add(ValueLine("习得条件：", $"{detail.Level} 级", unlockJobIcon));
        if (detail.Job is { Length: > 0 } job) footer.Children.Add(ValueLine("适用职业：", job));
        if ((!compact || showFullDescription) && detail.HasUnresolvedText) Footer("说明", "部分文本需要角色实时状态。");
        if (footer.Children.Count > 0) body.Children.Add(footer);
        var panel = new Border
        {
            Width = compact ? 354 : double.NaN, MaxWidth = compact ? 390 : 520,
            Padding = new Thickness(12), CornerRadius = new CornerRadius(7),
            Background = Surface, BorderBrush = Line, BorderThickness = new Thickness(1), Child = body
        };
        panel.SetValue(TextElement.ForegroundProperty, Ink);
        panel.SetValue(TextElement.FontSizeProperty, compact ? 13d : 14d);
        return panel;

        static TextBlock ValueLine(string label, string value, BitmapSource? inlineIcon = null)
        {
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap };
            line.Inlines.Add(new Run(label + " ") { Foreground = Secondary });
            if (inlineIcon != null)
            {
                var jobIcon = new Image { Source = inlineIcon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 4, 0) };
                line.Inlines.Add(new InlineUIContainer(jobIcon) { BaselineAlignment = BaselineAlignment.Center });
            }
            line.Inlines.Add(new Run(value));
            return line;
        }

        void Metric(string label, string value)
        {
            var field = new StackPanel { Margin = new Thickness(0, 0, 8, 5) };
            field.Children.Add(new TextBlock { Text = label, Foreground = Secondary, FontSize = 12 });
            field.Children.Add(new TextBlock { Text = value, FontWeight = FontWeights.Medium });
            fields.Children.Add(field);
        }

        void Footer(string label, string value)
        {
            footer.Children.Add(new TextBlock { Text = $"{label}  {value}", Foreground = Secondary, TextWrapping = TextWrapping.Wrap });
        }

        void Reference(string label, GameActionDetailReference reference)
        {
            if (navigate == null) { Footer(label, reference.Name); return; }
            var line = new TextBlock { Foreground = Secondary, TextWrapping = TextWrapping.Wrap };
            line.Inlines.Add(new Run(label + "  "));
            var link = new Hyperlink(new Run(compact ? reference.Name : reference.Name + $"  #{reference.Id}")) { Foreground = Link };
            link.Click += (_, _) => navigate(reference);
            line.Inlines.Add(link);
            footer.Children.Add(line);
        }
    }
}
