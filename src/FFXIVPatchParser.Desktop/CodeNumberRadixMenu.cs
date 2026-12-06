using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FFXIVPatchParser.Desktop;

internal enum CodeNumberRadix { Decimal, Hexadecimal, Binary }

internal static class CodeNumberRadixMenu
{
    public const ulong LargeConstantThreshold = ClientFunctionIndex.LargeIntegerHexThreshold;

    public static MenuItem[] CreateItems(Func<CodeNumberRadix, string> preview, Action<CodeNumberRadix> select)
    {
        return [Make("HEX", CodeNumberRadix.Hexadecimal), Make("DEC", CodeNumberRadix.Decimal), Make("BIN", CodeNumberRadix.Binary)];

        MenuItem Make(string name, CodeNumberRadix radix)
        {
            string value = preview(radix);
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new TextBlock { Text = name, Width = 38 });
            header.Children.Add(new TextBlock { Text = value, Margin = new Thickness(4, 0, 0, 0) });
            var item = new MenuItem { Header = header };
            AutomationProperties.SetName(item, $"{name} {value}");
            item.Click += (_, _) => select(radix);
            return item;
        }
    }

    public static string Format(ulong magnitude, CodeNumberRadix radix) => radix switch
    {
        CodeNumberRadix.Hexadecimal => "0x" + magnitude.ToString("X", CultureInfo.InvariantCulture),
        CodeNumberRadix.Binary => "0b" + magnitude.ToString("B", CultureInfo.InvariantCulture),
        _ => magnitude.ToString(CultureInfo.InvariantCulture)
    };

    public static bool TryParse(ReadOnlySpan<char> text, out ulong magnitude)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ulong.TryParse(text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out magnitude);
        if (text.StartsWith("0b", StringComparison.OrdinalIgnoreCase))
            return ulong.TryParse(text[2..], NumberStyles.AllowBinarySpecifier, CultureInfo.InvariantCulture, out magnitude);
        return ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out magnitude);
    }
}
