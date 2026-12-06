using System.Globalization;
using System.Numerics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FFXIVPatchParser.Desktop;

internal enum CodeNumberRadix { Decimal, Hexadecimal, Binary, UnsignedDecimal, SignedDecimal, Float, Double }

internal static class CodeNumberRadixMenu
{
    public const ulong LargeConstantThreshold = ClientFunctionIndex.LargeIntegerHexThreshold;

    public static MenuItem[] CreateItems(Func<CodeNumberRadix, string> preview, Action<CodeNumberRadix> select) =>
        CreateItems(0, preview, select);

    public static MenuItem[] CreateItems(int numberBytes, Func<CodeNumberRadix, string> preview, Action<CodeNumberRadix> select)
    {
        var items = new List<MenuItem>(5) { Make("HEX", CodeNumberRadix.Hexadecimal) };
        if (numberBytes is > 0 and <= 64)
        {
            int width = numberBytes * 8;
            items.Add(Make($"UINT{width}", CodeNumberRadix.UnsignedDecimal));
            items.Add(Make($"INT{width}", CodeNumberRadix.SignedDecimal));
            if (numberBytes == 4) items.Add(Make("FLOAT", CodeNumberRadix.Float));
            if (numberBytes == 8) items.Add(Make("DOUBLE", CodeNumberRadix.Double));
        }
        else items.Add(Make("DEC", CodeNumberRadix.Decimal));
        items.Add(Make("BIN", CodeNumberRadix.Binary));
        return items.ToArray();

        MenuItem Make(string name, CodeNumberRadix radix)
        {
            string value = preview(radix);
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new TextBlock { Text = name, Width = 61 });
            header.Children.Add(new TextBlock { Text = value, Margin = new Thickness(4, 0, 0, 0) });
            var item = new MenuItem { Header = header };
            AutomationProperties.SetName(item, $"{name} {value}");
            item.Click += (_, _) => select(radix);
            return item;
        }
    }

    public static string FormatBits(ulong bits, int numberBytes, CodeNumberRadix radix)
    {
        if (numberBytes is <= 0 or > 8) return Format(bits, radix);
        int shift = 64 - numberBytes * 8;
        bits &= ulong.MaxValue >> shift;
        return radix switch
        {
            CodeNumberRadix.SignedDecimal => (unchecked((long)(bits << shift)) >> shift).ToString(CultureInfo.InvariantCulture),
            CodeNumberRadix.Float when numberBytes == 4 => BitConverter.UInt32BitsToSingle((uint)bits).ToString("R", CultureInfo.InvariantCulture),
            CodeNumberRadix.Double when numberBytes == 8 => BitConverter.UInt64BitsToDouble(bits).ToString("R", CultureInfo.InvariantCulture),
            _ => Format(bits, radix)
        };
    }

    public static string FormatBits(ReadOnlySpan<byte> bits, CodeNumberRadix radix)
    {
        if (radix == CodeNumberRadix.Binary)
        {
            var binary = new StringBuilder(bits.Length * 8);
            for (int i = bits.Length - 1; i >= 0; i--)
                binary.Append(bits[i].ToString("B8", CultureInfo.InvariantCulture));
            string digits = binary.ToString().TrimStart('0');
            return digits.Length == 0 ? "0b0" : "0b" + digits;
        }
        var integer = new BigInteger(bits, isUnsigned: radix != CodeNumberRadix.SignedDecimal);
        if (radix != CodeNumberRadix.Hexadecimal) return integer.ToString(CultureInfo.InvariantCulture);
        string hex = integer.ToString("X", CultureInfo.InvariantCulture).TrimStart('0');
        return hex.Length == 0 ? "0x0" : "0x" + hex;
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
