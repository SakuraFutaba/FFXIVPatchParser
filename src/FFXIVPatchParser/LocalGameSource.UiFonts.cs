using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace FFXIVPatchParser;

public sealed record GameUiTextRun(GameTexture Texture, int Advance, int LineHeight, double Scale)
{
    public string FontPath => Texture.Path;
}

public static class GameUiFont
{
    public static string HotbarNumber(int oneBasedBar, bool shared)
    {
        if (oneBasedBar is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(oneBasedBar));
        if (shared) return ((char)(0xE08F + oneBasedBar)).ToString();
        return string.Concat(oneBasedBar.ToString(CultureInfo.InvariantCulture).Select(c => (char)(0xE060 + c - '0')));
    }
}

public sealed partial class LocalGameSource
{
    private readonly Dictionary<string, UiFontTable> uiFontTables = new();
    private readonly Dictionary<string, GameTexture> uiFontPages = new();

    // 快捷栏使用的三种字面。文本图包含完整行高，节点可按 ULD 对齐方式放置。
    public GameUiTextRun ReadUiTextRun(string text, int font, int pixelSize, uint colorArgb, uint edgeArgb = 0, int charSpacing = 0)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 256) throw new ArgumentOutOfRangeException(nameof(text));
        if (charSpacing is < -128 or > 127) throw new ArgumentOutOfRangeException(nameof(charSpacing));
        lock (gate)
        {
            var name = (font, pixelSize) switch
            {
                (0, 12) => "AXIS_12",
                (0, 18) => "AXIS_18",
                (1, 12 or 14 or 18) => $"MiedingerMid_{pixelSize}",
                (3, 24) => "TrumpGothic_23",
                _ => throw new NotSupportedException($"尚未核对游戏字体 {font} 的字号 {pixelSize}。")
            };
            var pagePrefix = "common/font/font";
            if (font == 0)
            {
                var cnName = $"ChnAXIS_{pixelSize}0";
                if (game.FileExists($"common/font/{cnName}.fdt"))
                {
                    name = cnName;
                    pagePrefix = "common/font/font_chn_";
                }
            }
            var path = $"common/font/{name}.fdt";
            if (!uiFontTables.TryGetValue(path, out var table))
            {
                var data = game.GetFile(path)?.Data ?? throw new FileNotFoundException("未找到游戏字体。", path);
                uiFontTables.Add(path, table = new UiFontTable(data));
            }
            return table.Render(text, colorArgb, edgeArgb, charSpacing, pixelSize, index =>
            {
                var page = $"{pagePrefix}{index + 1}.tex";
                if (!uiFontPages.TryGetValue(page, out var texture)) uiFontPages.Add(page, texture = ReadTexture(page));
                return texture;
            }, path);
        }
    }

    private sealed class UiFontTable
    {
        private readonly record struct Glyph(ushort Page, ushort X, ushort Y, byte Width, byte Height, sbyte NextX, sbyte OffsetY);
        private readonly Dictionary<uint, Glyph> glyphs = new();
        private readonly Dictionary<(uint, uint), int> kern = new();
        private readonly int lineHeight;
        private readonly float nominalSize;
        private static readonly int[] BgraChannel = [2, 1, 0, 3];

        public UiFontTable(byte[] data)
        {
            static void Check(bool condition)
            {
                if (!condition) throw new InvalidDataException("游戏字体 FDT 目录或字形度量无效。");
            }
            int Int(int i) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(i));
            ushort Short(int i) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i));
            Check(data.Length >= 32 && data.AsSpan(0, 8).SequenceEqual("fcsv0100"u8));
            var f = Int(8);
            var k = Int(12);
            Check(f >= 0 && f <= data.Length - 32 && k >= 0 && k <= data.Length - 16);
            Check(data.AsSpan(f, 4).SequenceEqual("fthd"u8) && data.AsSpan(k, 4).SequenceEqual("knhd"u8));
            var count = Int(f + 4);
            var pairs = Int(k + 4);
            nominalSize = BitConverter.Int32BitsToSingle(Int(f + 20));
            Check(float.IsFinite(nominalSize) && nominalSize > 0);
            lineHeight = Int(f + 24);
            Check(lineHeight is > 0 and <= 256 && count >= 0 && count <= (data.Length - f - 32) / 16 &&
                pairs >= 0 && pairs <= (data.Length - k - 16) / 16);
            for (var i = 0; i < count; i++)
            {
                var p = f + 32 + 16 * i;
                // 国服 ChnAXIS 的前两项都是空格，字距与大小一致。
                glyphs.TryAdd((uint)Int(p), new(Short(p + 6), Short(p + 8), Short(p + 10), data[p + 12],
                    data[p + 13], (sbyte)data[p + 14], (sbyte)data[p + 15]));
            }
            for (var i = 0; i < pairs; i++)
            {
                var p = k + 16 + 16 * i;
                var offset = Int(p + 12);
                Check(offset is >= -256 and <= 256);
                kern[((uint)Int(p), (uint)Int(p + 4))] = offset;
            }
        }

        public GameUiTextRun Render(string text, uint color, uint edge, int spacing, int targetSize, Func<int, GameTexture> getPage, string path)
        {
            var run = new List<(int X, Glyph Glyph)>();
            int pen = 0, width = 1;
            uint previous = 0;
            Span<byte> utf8 = stackalloc byte[4];
            foreach (var rune in text.EnumerateRunes())
            {
                var count = rune.EncodeToUtf8(utf8);
                uint key = 0;
                foreach (var b in utf8[..count]) key = key << 8 | b;
                // 国服字形查询失败后依次尝试 U+3013、连字符、U+3400。
                if (!glyphs.TryGetValue(key, out var glyph) &&
                    !glyphs.TryGetValue(key = 0xE38093, out glyph) &&
                    !glyphs.TryGetValue(key = 0x2D, out glyph) &&
                    !glyphs.TryGetValue(key = 0xE39080, out glyph)) continue;
                if (run.Count != 0) pen += spacing + kern.GetValueOrDefault((previous, key));
                run.Add((pen, glyph));
                // 部分字形在包围盒最右列仍有墨迹，描边需要一列额外像素。
                width = Math.Max(width, pen + glyph.Width + ((edge >> 24) != 0 ? 1 : 0));
                pen += glyph.Width + glyph.NextX;
                previous = key;
            }
            width = Math.Max(width, pen);
            var mask = new byte[width * lineHeight];
            foreach (var (left, glyph) in run)
            {
                var page = getPage(glyph.Page / 4);
                if (glyph.X + glyph.Width > page.Width || glyph.Y + glyph.Height > page.Height)
                    throw new InvalidDataException("游戏字体字形超出图集。");
                var channel = BgraChannel[glyph.Page % 4];
                for (var y = 0; y < glyph.Height; y++)
                for (var x = 0; x < glyph.Width; x++)
                {
                    var destY = y + glyph.OffsetY;
                    var destX = x + left;
                    if ((uint)destX >= width || (uint)destY >= lineHeight) continue;
                    var coverage = page.Bgra32[((glyph.Y + y) * page.Width + glyph.X + x) * 4 + channel];
                    var pos = destY * width + destX;
                    mask[pos] = Math.Max(coverage, mask[pos]);
                }
            }
            var pixels = new byte[mask.Length * 4];
            for (var y = 0; y < lineHeight; y++)
            for (var x = 0; x < width; x++)
            {
                var i = y * width + x;
                var fillAlpha = (int)(color >> 24) * mask[i] / 255;
                var outline = 0;
                if ((edge >> 24) != 0)
                {
                    for (var yy = Math.Max(0, y - 1); yy <= Math.Min(lineHeight - 1, y + 1); yy++)
                    for (var xx = Math.Max(0, x - 1); xx <= Math.Min(width - 1, x + 1); xx++)
                        outline = Math.Max(outline, mask[yy * width + xx]);
                }
                var outlineAlpha = (int)(edge >> 24) * outline / 255 * (255 - fillAlpha) / 255;
                var alpha = fillAlpha + outlineAlpha;
                if (alpha == 0) continue;
                pixels[i * 4 + 3] = (byte)alpha;
                for (var c = 0; c < 3; c++)
                    pixels[i * 4 + c] = (byte)(((byte)(color >> (8 * c)) * fillAlpha + (byte)(edge >> (8 * c)) * outlineAlpha) / alpha);
            }
            return new(new GameTexture(path, width, lineHeight, pixels), Math.Max(0, pen), lineHeight, targetSize / (double)nominalSize);
        }
    }
}
