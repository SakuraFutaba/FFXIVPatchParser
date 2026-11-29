using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nodes = Lumina.Data.Parsing.Uld.NodeData;

namespace FFXIVPatchParser.Desktop;

public partial class UldBrowser
{
    private readonly Dictionary<(string Text, int Font, int Size, uint Color, uint Edge), (BitmapSource Bitmap, double Advance, double Height, double Scale)> actionBarText = [];

    private void SetGameText(LayoutNode node, string text, int font, int size, uint color, uint edge,
        int? width = null, int? height = null, int? x = null, int? y = null, int? alignment = null)
    {
        if (source == null) return;
        var key = (text, font, size, color, edge);
        if (!actionBarText.TryGetValue(key, out var run))
        {
            var rendered = source.ReadUiTextRun(text, font, size, color, edge);
            var texture = rendered.Texture;
            var bitmap = BitmapSource.Create(texture.Width, texture.Height, 96, 96, PixelFormats.Bgra32, null, texture.Bgra32, texture.Width * 4);
            bitmap.Freeze();
            actionBarText.Add(key, run = (bitmap, rendered.Advance * rendered.Scale, rendered.LineHeight * rendered.Scale, rendered.Scale));
        }
        if (node.Image == null)
        {
            node.Image = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
            node.Canvas.Children.Add(node.Image);
        }
        node.Image.Source = run.Bitmap;
        node.Image.Width = run.Bitmap.PixelWidth * run.Scale;
        node.Image.Height = run.Bitmap.PixelHeight * run.Scale;
        node.IsDynamicImage = node.HasImage = true;
        node.Canvas.Width = width ?? node.Node.W;
        node.Canvas.Height = height ?? node.Node.H;
        if (x != null || y != null)
            node.SetInitialPose(new(new Vector(x ?? node.Node.X, y ?? node.Node.Y), null, null, null, null));
        var align = alignment ?? (node.Node.Node is Nodes.TextNode data ? data.Alignment : 0);
        var left = (align % 3) switch { 1 => (node.Canvas.Width - run.Advance) / 2, 2 => node.Canvas.Width - run.Advance, _ => 0 };
        var top = (align / 3) switch { 1 => (node.Canvas.Height - run.Height) / 2, 2 => node.Canvas.Height - run.Height, _ => 0 };
        Canvas.SetLeft(node.Image, Math.Floor(left));
        Canvas.SetTop(node.Image, Math.Floor(top));
    }
}
