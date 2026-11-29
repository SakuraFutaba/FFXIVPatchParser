using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace FFXIVPatchParser.Desktop;

internal static class PreviewSurfaceMaterial
{
    public static byte CutoffByte(GameModelMaterial material) => material.AlphaMode == GameMaterialAlphaMode.Opaque
        ? (byte)0 : (byte)Math.Ceiling(Math.Clamp(material.AlphaCutoff, 0, 1) * 255);

    public static Material CreateModel(GameTexture texture, GameModelMaterial info)
    {
        var cutoff = CutoffByte(info);
        if (info.MetalnessTexture is not { } metal)
        {
            var baseMaterial = Create(texture, info.AlphaMode, cutoff);
            if (info.EmissiveTexture is not { } glow) return baseMaterial;
            var emissive = new EmissiveMaterial(Create(glow, info.AlphaMode, cutoff).Brush);
            var combined = new MaterialGroup();
            combined.Children.Add(baseMaterial);
            combined.Children.Add(emissive);
            combined.Freeze();
            return combined;
        }

        var diffuse = (byte[])texture.Bgra32.Clone();
        var reflection = (byte[])texture.Bgra32.Clone();
        for (var y = 0; y < texture.Height; y++)
        for (var x = 0; x < texture.Width; x++)
        {
            var index = (y * texture.Width + x) * 4;
            var amount = metal.Bgra32[(y * metal.Height / texture.Height * metal.Width + x * metal.Width / texture.Width) * 4] / 255f;
            for (var channel = 0; channel < 3; channel++)
            {
                var baseColor = texture.Bgra32[index + channel];
                // WPF 的环境光只作用于漫反射，预留部分环境反射近似金属的间接光。
                diffuse[index + channel] = (byte)MathF.Round(baseColor * MathF.Sqrt(1 - 0.85f * amount));
                reflection[index + channel] = (byte)MathF.Round(baseColor * MathF.Sqrt(amount));
            }
        }
        var group = new MaterialGroup();
        group.Children.Add(Create(texture with { Bgra32 = diffuse }, info.AlphaMode, cutoff));
        var specular = Create(texture with { Bgra32 = reflection }, info.AlphaMode, cutoff);
        group.Children.Add(new SpecularMaterial(specular.Brush, 32));
        group.Freeze();
        return group;
    }

    public static DiffuseMaterial Create(GameTexture texture, GameMaterialAlphaMode alpha, byte cutoff)
    {
        var pixels = texture.Bgra32;
        var format = PixelFormats.Bgr32;
        if (alpha != GameMaterialAlphaMode.Opaque)
        {
            format = PixelFormats.Bgra32;
            if (alpha == GameMaterialAlphaMode.Mask || cutoff != 0)
            {
                // WPF 没有片元裁剪，在贴图副本上应用阈值。原始纹理仍可查看和导出。
                pixels = (byte[])pixels.Clone();
                for (var offset = 0; offset < pixels.Length; offset += 4)
                {
                    var opacity = pixels[offset + 3];
                    if (opacity == 0 || opacity < cutoff) pixels.AsSpan(offset, 4).Clear();
                    else if (alpha == GameMaterialAlphaMode.Mask) pixels[offset + 3] = 255;
                }
            }
        }
        var image = BitmapSource.Create(texture.Width, texture.Height, 96, 96, format, null,
            pixels, checked(texture.Width * 4));
        var brush = new ImageBrush(image)
        {
            Stretch = Stretch.Fill,
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 1, 1)
        };
        var material = new DiffuseMaterial(brush);
        material.Freeze();
        return material;
    }
}
