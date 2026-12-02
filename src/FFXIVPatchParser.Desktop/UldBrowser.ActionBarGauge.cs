using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Uld;

namespace FFXIVPatchParser.Desktop;

public partial class UldBrowser
{
    private sealed class ActionBarHudResource(UldFile file, IReadOnlyDictionary<uint, BitmapSource> images)
    {
        private readonly Dictionary<(uint List, uint Part), BitmapSource> crops = [];
        public UldFile File { get; } = file;
        public Dictionary<uint, UldTimeline> Timelines { get; } = file.Timelines.DistinctBy(t => t.Id).ToDictionary(t => t.Id, t => new UldTimeline(t));
        public Dictionary<uint, UldRoot.ComponentData> Components { get; } = file.Components.DistinctBy(component => component.Id)
            .ToDictionary(component => component.Id);
        public Dictionary<uint, (uint Start, uint End, Keyframes.ColorKeyframe Key)[]> ColorKeys { get; } =
            file.Timelines.DistinctBy(t => t.Id).ToDictionary(t => t.Id, t => t.FrameData.SelectMany(s => s.KeyGroups
                .Where(group => group.Usage == UldRoot.KeyUsage.NodeColor).SelectMany(group => group.Frames.OfType<Keyframes.ColorKeyframe>())
                .Select(key => (s.StartFrame, s.EndFrame, key))).ToArray());
        private readonly Dictionary<(uint List, uint Part, GaugeTint Tint), BitmapSource> coloredParts = [];

        public BitmapSource? Tinted(uint list, uint part, GaugeTint tint)
        {
            if (tint == GaugeTint.Neutral) return Crop(list, part);
            var key = (list, part, tint);
            if (coloredParts.TryGetValue(key, out var cached)) return cached;
            if (Crop(list, part) is not { } source) return null;
            var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int stride = bitmap.PixelWidth * 4;
            var pixels = new byte[stride * bitmap.PixelHeight];
            bitmap.CopyPixels(pixels, stride, 0);
            for (int p = 0; p < pixels.Length; p += 4)
            {
                pixels[p] = (byte)Math.Clamp(pixels[p] * tint.B / 100 + tint.AddB, 0, 255);
                pixels[p + 1] = (byte)Math.Clamp(pixels[p + 1] * tint.G / 100 + tint.AddG, 0, 255);
                pixels[p + 2] = (byte)Math.Clamp(pixels[p + 2] * tint.R / 100 + tint.AddR, 0, 255);
            }
            var result = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            result.Freeze();
            return coloredParts[key] = result;
        }
        public BitmapSource? Crop(uint list, uint part) => CropUld(File, images, crops, list, part);
    }

    private sealed record ActionBarGaugeVisual(string Name, bool Simple, Canvas Canvas, IReadOnlyList<LayoutNode> Nodes,
        IReadOnlyDictionary<uint, LayoutNode> Main, ActionBarHudResource Resource)
    {
        public ILookup<DependencyObject, LayoutNode> Children { get; } = Nodes.ToLookup(node => node.Canvas.Parent);
    }
    private readonly Dictionary<(string Name, int Theme), ActionBarHudResource?> gaugeResources = [];
    private readonly List<ActionBarGaugeVisual> currentGaugeVisuals = [];
    private readonly HashSet<(string Name, int Theme)> pendingGauges = [];
    private readonly DancerHudState dancerHud = new();
    private double actionBarHudTime;
    private Border? actionBarCastPanel;
    private TextBlock? actionBarCastName, actionBarCastTime;
    private ProgressBar? actionBarCastProgress;
    private static bool SupportsJobGauge(string name) => name is "JobHudDNC0" or "JobHudDNC1" or "JobHudBLM0" or "JobHudBLM1";

    private IEnumerable<(string Name, ActionBarHudElement Layout)> CurrentJobGaugeLayouts()
    {
        if (actionBarConfiguration is not { } config || actionBarJobs.FirstOrDefault(job => job.Id == preferredActionBarJob)?.Abbreviation is not { Length: 3 } jobCode)
            yield break;
        if (!jobCode.All(char.IsAsciiLetter)) yield break;
        var names = new List<string> { $"JobHud{jobCode}0", $"JobHud{jobCode}1", $"JobHud{jobCode}2" };
        if (jobCode == "NIN") names.Add("JobHudNIN1v70");
        if (jobCode == "SCH") names.Add("JobHudACN0");
        var layout = ChoiceId(ActionBarHudLayout);
        foreach (var name in names)
        {
            var hash = ActionBarConfiguration.HudElementNameHash(name);
            if (config.HudElements.FirstOrDefault(element => element.LayoutNumber == layout && element.NameHash == hash) is { } item)
                yield return (name, item);
        }
    }

    private void AddActionBarGaugeHud(Canvas target, int width, int height)
    {
        var global = actionBarConfiguration?.GlobalScale ?? 1;
        var layout = ChoiceId(ActionBarHudLayout);
        var gauges = CurrentJobGaugeLayouts().ToArray();
        if (gauges.Length > 0)
        {
            ActionBarSettingsInfo.Text += $" · {gauges.Length} 个量谱设置" + (gauges.Any(gauge => SupportsJobGauge(gauge.Name)) ? " · 100 级演练" : "");
            ActionBarSettingsInfo.ToolTip = "点击画布后可使用已导入的快捷键。\n" + string.Join("\n", gauges.Select(gauge =>
                $"{gauge.Name} · ({gauge.Layout.X:0.##}%, {gauge.Layout.Y:0.##}%) · {gauge.Layout.Scale:P0} · " +
                $"{((gauge.Layout.Option1 & 1) == 1 ? "简易" : "普通")} · {(gauge.Layout.Visible ? "显示" : "隐藏")}"));
        }
        foreach (var (name, saved) in gauges)
        {
            if ((!saved.Visible && ShowHidden.IsChecked != true) || !SupportsJobGauge(name)) continue;
            if (gaugeResources.GetValueOrDefault((name, Theme.SelectedIndex)) is not { } resource) continue;
            var nodes = new List<LayoutNode>();
            var canvas = CreateHudCanvas(target, width, height, saved, global);
            var simple = (saved.Option1 & 1) != 0;
            AddNodes(canvas, resource.File.WidgetData.Nodes, new HashSet<uint>(), 0, overlay: resource, overlayNodes: nodes);
            canvas.IsHitTestVisible = false;
            currentGaugeVisuals.Add(new(name, simple, canvas, nodes,
                nodes.Where(node => node.ComponentId == 0).DistinctBy(node => node.Node.NodeId).ToDictionary(node => node.Node.NodeId), resource));
        }

        var castHash = ActionBarConfiguration.HudElementNameHash("_CastBar");
        var cast = actionBarConfiguration?.HudElements.FirstOrDefault(element => element.LayoutNumber == layout && element.NameHash == castHash);
        if (cast == null || cast.Visible || ShowHidden.IsChecked == true)
            AddActionBarCastPanel(target, width, height, cast, global);
        UpdateActionBarGaugePreview(actionBarHudTime);
    }

    private static Canvas CreateHudCanvas(Canvas target, int width, int height, ActionBarHudElement saved, double global)
    {
        var (x, y) = saved.GetTopLeft(width, height, global);
        var scale = saved.Scale * global;
        var canvas = new Canvas
        {
            RenderTransform = new ScaleTransform(scale, scale),
            Opacity = (saved.Opacity == 0 ? 255 : saved.Opacity) / 255d
        };
        Canvas.SetLeft(canvas, x);
        Canvas.SetTop(canvas, y);
        target.Children.Add(canvas);
        return canvas;
    }

    private void ClearActionBarHudVisuals()
    {
        currentGaugeVisuals.Clear();
        SingleBarCastOverlay?.Children.Clear();
        actionBarCastPanel = null;
        actionBarCastName = actionBarCastTime = null;
        actionBarCastProgress = null;
    }

    private void QueueActionBarGauges()
    {
        if (!IsActionBarPreview || !ShowsActionBarHud || source is not { } game || stopped) return;
        foreach (var (name, _) in CurrentJobGaugeLayouts())
        {
            if (!SupportsJobGauge(name)) continue;
            var key = (name, Theme.SelectedIndex);
            if (gaugeResources.ContainsKey(key) || !pendingGauges.Add(key)) continue;
            _ = LoadActionBarGauge(game, key, sourceLifetime.Token);
        }
    }

    private async Task LoadActionBarGauge(LocalGameSource game, (string Name, int Theme) key, CancellationToken token)
    {
        ActionBarHudResource? result = null;
        try
        {
            result = await ReadTracked(() =>
            {
                token.ThrowIfCancellationRequested();
                var file = game.ReadUld(key.Name);
                var images = new Dictionary<uint, BitmapSource>();
                foreach (var asset in file.AssetData)
                {
                    token.ThrowIfCancellationRequested();
                    var path = new string(asset.Path).TrimEnd('\0');
                    BitmapSource? bitmap = null;
                    if (key.Theme > 0 && path.StartsWith("ui/uld/", StringComparison.OrdinalIgnoreCase) &&
                        (asset.ThemeSupportBitmask & (1 << (key.Theme - 1))) != 0)
                    {
                        var themed = $"ui/uld/img{key.Theme:D2}/" + path[7..];
                        if (game.UldAssetExists(themed)) bitmap = DecodeTexture(game, themed, out _);
                    }
                    bitmap ??= DecodeTexture(game, path, out _);
                    if (bitmap != null) images[asset.Id] = bitmap;
                }
                return new ActionBarHudResource(file, images);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(game, source) && !stopped) Status.Text = $"无法加载 {key.Name}：{ex.Message}";
        }
        if (!ReferenceEquals(game, source) || token.IsCancellationRequested || stopped) return;
        pendingGauges.Remove(key);
        gaugeResources[key] = result;
        if (result != null && IsActionBarPreview && ShowsActionBarHud && Theme.SelectedIndex == key.Theme) Render();
    }

    private void AddActionBarCastPanel(Canvas target, double width = 0, double height = 0, ActionBarHudElement? saved = null, double global = 1)
    {
        var owner = saved == null ? target : CreateHudCanvas(target, (int)width, (int)height, saved, global);
        actionBarCastName = new TextBlock { Foreground = Brushes.WhiteSmoke, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        actionBarCastTime = new TextBlock { Foreground = Brushes.LightSteelBlue, Margin = new Thickness(8, 0, 0, 0) };
        var labels = new DockPanel();
        DockPanel.SetDock(actionBarCastTime, Dock.Right);
        labels.Children.Add(actionBarCastTime);
        labels.Children.Add(actionBarCastName);
        actionBarCastProgress = new ProgressBar { Minimum = 0, Maximum = 1, Height = 5, Margin = new Thickness(0, 5, 0, 0), Foreground = Brushes.Goldenrod };
        var content = new StackPanel();
        content.Children.Add(labels);
        content.Children.Add(actionBarCastProgress);
        actionBarCastPanel = new Border
        {
            Width = saved?.Width ?? 220, Padding = new Thickness(8, 5, 8, 6), Background = new SolidColorBrush(Color.FromArgb(226, 24, 32, 44)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(84, 98, 114)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            Visibility = Visibility.Collapsed, IsHitTestVisible = false, Child = content
        };
        Canvas.SetLeft(actionBarCastPanel, saved == null ? Math.Max(0, (width - 220) / 2) : 0);
        Canvas.SetTop(actionBarCastPanel, saved == null ? (height > 0 ? height * .68 : 4) : 0);
        owner.Children.Add(actionBarCastPanel);
    }

    partial void UpdateActionBarCombatCast(string? actionName, double elapsedSeconds, double durationSeconds)
    {
        if (actionBarCastPanel == null) return;
        bool visible = actionName != null && durationSeconds > 0;
        actionBarCastPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) return;
        actionBarCastName!.Text = actionName;
        actionBarCastTime!.Text = $"{Math.Max(0, durationSeconds - elapsedSeconds):0.00} 秒";
        actionBarCastProgress!.Value = Math.Clamp(elapsedSeconds / durationSeconds, 0, 1);
    }
}
