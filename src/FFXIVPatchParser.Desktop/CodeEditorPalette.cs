using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

internal static class CodeEditorPalette
{
    // VS Code Light 2026，语义类别优先采用 C# 扩展的 scope 映射。
    internal static Brush Background { get; } = Brushes.White;
    internal static Brush Foreground { get; } = Brush(0xFF202020);
    internal static Brush Caret { get; } = Foreground;
    internal static Brush LineNumber { get; } = Brush(0xFF606060);
    internal static Brush Selection { get; } = Brush(0x400069CC);
    internal static Brush InactiveSelection { get; } = Brush(0x1A0069CC);
    internal static Brush CurrentLineBackground { get; } = Brush(0x40EAEAEA);
    internal static Brush CurrentLineBorder { get; } = Brushes.Transparent;
    internal static Brush Hover { get; } = Brush(0x15000000);
    internal static Brush Symbol { get; } = Brush(0x260069CC);
    internal static Brush SelectionMatch { get; } = Brush(0x150069CC);
    internal static Brush BracketBackground { get; } = Selection;
    internal static Brush BracketBorder { get; } = Brush(0xFFF0F1F2);
    internal static Brush[] Rainbow { get; } = [Brush(0xFF0431FA), Brush(0xFF319331), Brush(0xFF7B3814)];
    internal static Brush Keyword { get; } = Brush(0xFFCF222E);
    internal static Brush ControlKeyword { get; } = Brush(0xFFAF00DB);
    internal static Brush Function { get; } = Brush(0xFF8250DF);
    internal static Brush Type { get; } = Brush(0xFF267F99);
    internal static Brush Field { get; } = Brush(0xFF001080);
    internal static Brush Variable { get; } = Brush(0xFF1F2328);
    internal static Brush Parameter { get; } = Brush(0xFF953800);
    internal static Brush Constant { get; } = Brush(0xFF0550AE);
    internal static Brush Number { get; } = Brush(0xFF098658);
    internal static Brush String { get; } = Brush(0xFF0A3069);
    internal static Brush Escape { get; } = Brush(0xFFEE0000);
    internal static Brush Preprocessor { get; } = Brushes.Blue;
    internal static Brush Operator { get; } = Brushes.Black;
    internal static Brush Comment { get; } = Brush(0xFF6E7781);
    internal static Brush DocumentationTag { get; } = Constant;

    private static Brush Brush(uint argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }
}
