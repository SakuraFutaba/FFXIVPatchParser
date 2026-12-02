using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumina.Data.Parsing.Uld;
using Nodes = Lumina.Data.Parsing.Uld.NodeData;

namespace FFXIVPatchParser.Desktop;

public partial class UldBrowser
{
    private void DrawDancerSteps(ActionBarGaugeVisual gauge, double now)
    {
        var steps = dancerHud.Dancing(now) ? dancerHud.Steps : Array.Empty<uint>();
        var finishTime = dancerHud.Remaining(1821, now);
        var seconds = (int)Math.Floor(finishTime + .5);
        var state = (steps, dancerHud.Performed, seconds, finishTime > 0, finishTime <= 9.5);
        if (Equals(gauge.Canvas.Tag, state)) return;
        gauge.Canvas.Tag = state;

        // 第一步和第三步分属不同的布局片段。容器读取父时钟，组件内部的舞步颜色另有局部时钟。
        var layoutFrame = steps.Length switch { 2 => 20u, 4 => 30u, _ => 1u };
        var firstSlot = gauge.Simple ? 3u : 17u;
        uint ChildFrame(LayoutNode node, uint frame, int slot)
        {
            var id = node.Node.NodeId;
            if (node.ComponentId == 0)
            {
                if (id is 2 or 16) return layoutFrame;
                if (id is 7 or 21)
                {
                    if (finishTime <= 0) return 1;
                    if (finishTime <= 9.5) return gauge.Simple ? 36u : 63u;
                    return gauge.Simple ? 25u : 16u;
                }
                if (id is 8 or 24 or 26) return 1;
            }
            if (slot >= 0 && slot < steps.Length)
            {
                if (id == 1 && node.ComponentId != 0)
                    return slot < dancerHud.Performed ? (gauge.Simple ? 80u : 85u) : slot == dancerHud.Performed ? 30u : 20u;
                if (node.ComponentId == 1001 && id == 3 || node.ComponentId == 1002 && id is 8 or 10)
                    return 1 + (steps[slot] - 15999) * 10;
            }
            return frame;
        }

        void Visit(LayoutNode node, uint frame, int slot, GaugeTint inherited)
        {
            if (!SampleGaugeNode(gauge, node, frame, inherited, out var tint)) return;
            var id = node.Node.NodeId;
            if (node.ComponentId == 0 && id >= firstSlot && id < firstSlot + 4) slot = (int)(id - firstSlot);
            if (node.Node.Node is Nodes.TextNode text)
                WriteGaugeNumber(node, text, seconds);
            var next = ChildFrame(node, frame, slot);
            foreach (var child in gauge.Children[node.Canvas]) Visit(child, next, slot, tint);
        }

        if (gauge.Main.TryGetValue(1, out var root)) Visit(root, gauge.Simple ? 11u : 1u, -1, GaugeTint.Neutral);
    }

    private void DrawDancerFeathers(ActionBarGaugeVisual gauge)
    {
        int esprit = dancerHud.Esprit, feathers = dancerHud.Feathers;
        var state = (esprit, feathers);
        if (Equals(gauge.Canvas.Tag, state)) return;
        gauge.Canvas.Tag = state;

        uint ChildFrame(LayoutNode node, uint frame, int slot)
        {
            var id = node.Node.NodeId;
            if (node.ComponentId == 0)
                return id switch
                {
                    2 => 20, // 启用伶俐条的简易布局。
                    9 => esprit < 50 ? 1u : esprit < 100 ? 11u : 41u,
                    13 => esprit < 50 ? 11u : esprit < 100 ? 21u : 76u,
                    14 => esprit < 10 ? 1u : esprit < 100 ? 6u : 11u,
                    21 => feathers < 4 ? 1u : 21u,
                    _ => frame
                };
            if (id == 1 && node.ComponentId is 1005 or 1006)
                return slot < feathers ? (gauge.Simple ? 20u : 40u) : 1u;
            if (node.ComponentId == 1001 && id is 2 or 4 or 6)
                return id == 2 ? (uint)Math.Max(1, esprit) : 1;
            if (node.ComponentId == 1005 && id == 3) return feathers == 4 ? 11u : 1u;
            if (node.ComponentId == 1002 && id == 3) return esprit == 100 ? 1u : 11u;
            return frame;
        }

        void Visit(LayoutNode node, uint frame, int slot, GaugeTint inherited)
        {
            if (!SampleGaugeNode(gauge, node, frame, inherited, out var tint)) return;
            var id = node.Node.NodeId;
            if (node.ComponentId == 0 && node.Node.NodeType is 1005 or 1006)
                slot = (int)id - (gauge.Simple ? 4 : 22);
            if (node.Node.Node is Nodes.TextNode text) WriteGaugeNumber(node, text, esprit);
            if (node.ComponentId == 1002 && id is 4 or 5 or 6)
            {
                // 第 4 节点为当前值，另外两层是增减过渡。
                node.Canvas.Clip = new RectangleGeometry(new Rect(0, 0, id == 4 ? node.Node.W * esprit / 100d : 0, node.Node.H));
            }
            var next = ChildFrame(node, frame, slot);
            foreach (var child in gauge.Children[node.Canvas]) Visit(child, next, slot, tint);
        }

        if (gauge.Main.TryGetValue(1, out var root)) Visit(root, gauge.Simple ? 1u : 11u, -1, GaugeTint.Neutral);
    }

    private void WriteGaugeNumber(LayoutNode node, Nodes.TextNode text, int value)
    {
        var digits = value.ToString(CultureInfo.InvariantCulture);
        SetGameText(node, digits, (int)text.Font, text.FontSize, 0xffffffff, 0xff262424);
        node.Canvas.ToolTip = digits;
    }

    private readonly record struct GaugeTint(int R, int G, int B, int AddR, int AddG, int AddB)
    {
        public static GaugeTint Neutral => new(100, 100, 100, 0, 0, 0);
        public GaugeTint Inherit(GaugeTint parent) => new(R * parent.R / 100, G * parent.G / 100, B * parent.B / 100,
            AddR * parent.R / 100 + parent.AddR, AddG * parent.G / 100 + parent.AddG, AddB * parent.B / 100 + parent.AddB);
    }

    private static bool SampleGaugeNode(ActionBarGaugeVisual gauge, LayoutNode node, uint frame, GaugeTint inherited, out GaugeTint tint)
    {
        var data = node.Node;
        var pose = default(NodePose);
        tint = inherited;
        bool active = !gauge.Resource.Timelines.TryGetValue(data.TimelineId, out var timeline) || timeline.TrySample(frame, out pose);
        node.Canvas.Visibility = active ? Visibility.Visible : Visibility.Hidden;
        if (!active) return false;
        node.Apply(pose);
        var local = new GaugeTint(data.MultiplyRed, data.MultiplyGreen, data.MultiplyBlue, data.AddRed, data.AddGreen, data.AddBlue);
        if (gauge.Resource.ColorKeys.TryGetValue(data.TimelineId, out var keys))
            foreach (var (start, end, key) in keys)
                if (frame >= start && frame <= end && frame >= key.Keyframe.Time)
                    local = new(key.MultiplyRed, key.MultiplyGreen, key.MultiplyBlue, key.AddRed, key.AddGreen, key.AddBlue);
        tint = local.Inherit(inherited);
        if (data.ClipCount > 0) node.Canvas.ClipToBounds = true;
        if (data.Node is Nodes.ImageNode image && node.Image != null &&
            gauge.Resource.Tinted(image.PartListId, pose.PartId ?? image.PartId, tint) is { } bitmap)
        {
            if (image.Wrap == 3 && (data.W > bitmap.PixelWidth || data.H > bitmap.PixelHeight))
            {
                if (node.Image.Tag != bitmap)
                {
                    var tile = new ImageBrush(bitmap) { TileMode = TileMode.FlipXY, ViewportUnits = BrushMappingMode.Absolute,
                        Viewport = new Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight) };
                    var drawing = new DrawingImage(new GeometryDrawing(tile, null, new RectangleGeometry(new Rect(0, 0, data.W, data.H))));
                    drawing.Freeze();
                    node.Image.Source = drawing;
                    node.Image.Tag = bitmap;
                }
            }
            else
            {
                node.Image.Source = bitmap;
                if (pose.PartId != null) { node.Image.Width = bitmap.PixelWidth; node.Image.Height = bitmap.PixelHeight; }
            }
        }
        if (data.Node is Nodes.NineGridNode grid && gauge.Resource.Tinted(grid.PartListId, grid.PartId, tint) is { } gridBitmap)
        {
            if (node.Image == null)
            {
                node.Image = new Image { Width = data.W, Height = data.H };
                node.Canvas.Children.Insert(0, node.Image);
            }
            if (node.Image.Tag != gridBitmap)
            {
                node.Image.Source = GaugeNineGrid(gridBitmap, grid, data.W, data.H);
                node.Image.Tag = gridBitmap;
            }
        }
        return true;
    }
    // 国服舞者 ULD 的九宫格均使用 Divide / Scale，保留边缘像素宽度，只拉伸中段。
    private static DrawingImage GaugeNineGrid(BitmapSource bitmap, Nodes.NineGridNode grid, int width, int height)
    {
        static int[] Cuts(int size, int before, int after)
        {
            if (before + after > size) { before = size * before / (before + after); after = size - before; }
            return [0, before, size - after, size];
        }
        var sx = Cuts(bitmap.PixelWidth, grid.LeftOffset, grid.RightOffset);
        var sy = Cuts(bitmap.PixelHeight, grid.TopOffset, grid.BottomOffset);
        var dx = Cuts(width, grid.LeftOffset, grid.RightOffset);
        var dy = Cuts(height, grid.TopOffset, grid.BottomOffset);
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 3; x++)
                {
                    var rect = new Int32Rect(sx[x], sy[y], sx[x + 1] - sx[x], sy[y + 1] - sy[y]);
                    if (rect.Width > 0 && rect.Height > 0 && dx[x + 1] > dx[x] && dy[y + 1] > dy[y])
                        dc.DrawImage(new CroppedBitmap(bitmap, rect), new Rect(dx[x], dy[y], dx[x + 1] - dx[x], dy[y + 1] - dy[y]));
                }
        var result = new DrawingImage(drawing);
        result.Freeze();
        return result;
    }
}
