using System.Globalization;

namespace FFXIVPatchParser.Desktop;

internal sealed class CppNumber
{
    internal int Start { get; set; }
    internal int Length { get; set; }
    internal int OriginalLength { get; private set; }
    internal int ByteWidth { get; private init; }
    internal ulong Magnitude { get; private init; }
    internal bool IsFloating { get; private init; }
    internal bool IsNegative => sign.Length != 0;
    internal string Suffix { get; private init; } = "";
    private string sign = "";
    private bool decimalLiteral;
    private ulong bits;

    internal string? ConstantMeaning => IsFloating ? ClientFloatingConstants.Describe(bits, ByteWidth) : null;

    internal string Preview(CodeNumberRadix radix) => CodeNumberRadixMenu.FormatBits(bits, ByteWidth, radix);

    internal void SetDisplay(int start, int length)
    {
        Start = start;
        Length = OriginalLength = length;
    }

    internal string Format(CodeNumberRadix radix)
    {
        string value = Preview(radix);
        return radix switch
        {
            CodeNumberRadix.Float => FloatLiteral(value, "f"),
            CodeNumberRadix.Double => FloatLiteral(value, ""),
            CodeNumberRadix.UnsignedDecimal => value + (ByteWidth == 8 ? "ULL" : "U"),
            CodeNumberRadix.SignedDecimal => SignedLiteral(value),
            CodeNumberRadix.Hexadecimal or CodeNumberRadix.Binary =>
                value + (ByteWidth == 8 ? "ULL" : IsFloating || Suffix.Contains('u', StringComparison.OrdinalIgnoreCase) ? "U" : ""),
            _ => sign + FormatInteger(radix)
        };
    }

    private string SignedLiteral(string value)
    {
        if (ByteWidth == 8 && value == "-9223372036854775808")
            return "(-9223372036854775807LL - 1)";
        if (ByteWidth == 4 && value == "-2147483648")
            return "(-2147483647 - 1)";
        return ByteWidth == 8 ? value + "LL" : value;
    }

    private static string FloatLiteral(string value, string suffix)
    {
        if (value == "NaN") return "NAN";
        if (value == "Infinity") return "INFINITY";
        if (value == "-Infinity") return "(-INFINITY)";
        if (!value.Contains('.') && !value.Contains('E') && !value.Contains('e')) value += ".0";
        return value + suffix;
    }

    internal string FormatInteger(CodeNumberRadix radix)
    {
        string displaySuffix = Suffix;
        string flags = Suffix.ToUpperInvariant();
        // Windows x64 下 int 和 long 都是 32 位，换进制时仍使用原字面量的类型。
        if (!decimalLiteral && radix == CodeNumberRadix.Decimal && !flags.Contains('U') &&
            (Magnitude > long.MaxValue || Magnitude is > int.MaxValue and <= uint.MaxValue && flags is "" or "L"))
            displaySuffix += "U";
        if (decimalLiteral && radix != CodeNumberRadix.Decimal && Magnitude is > int.MaxValue and <= uint.MaxValue && flags is "" or "L")
            displaySuffix = flags.Length == 0 ? "LL" : Suffix + Suffix;
        return CodeNumberRadixMenu.Format(Magnitude, radix) + displaySuffix;
    }

    internal static int? UnaryMinusStart(ReadOnlySpan<char> before)
    {
        before = before.TrimEnd();
        if (before.IsEmpty || before[^1] != '-') return null;
        int minus = before.Length - 1;
        var prefix = before[..minus].TrimEnd();
        if (prefix.IsEmpty || "(=,:[{?+-*/%&|!~<>".Contains(prefix[^1])) return minus;
        int start = prefix.Length;
        while (start > 0 && (char.IsLetterOrDigit(prefix[start - 1]) || prefix[start - 1] == '_')) start--;
        return prefix[start..] is "return" or "case" or "throw" ? minus : null;
    }

    internal static bool TryParse(string text, string sign, int castBytes, bool castFloat, out CppNumber value)
    {
        value = null!;
        string literal = text.Replace("'", "");
        bool hex = literal.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        bool binary = literal.StartsWith("0b", StringComparison.OrdinalIgnoreCase);
        if (!hex && !binary && literal.AsSpan().IndexOfAny('.', 'e', 'E') >= 0)
        {
            bool sourceSingle = literal[^1] is 'f' or 'F';
            bool single = castFloat ? castBytes == 4 : sourceSingle;
            if (literal[^1] is 'f' or 'F' or 'l' or 'L') literal = literal[..^1];
            string signed = (sign.Length != 0 ? "-" : "") + literal;
            double real;
            if (sourceSingle || single)
            {
                if (!float.TryParse(signed, NumberStyles.Float, CultureInfo.InvariantCulture, out float narrow)) return false;
                real = narrow;
            }
            else if (!double.TryParse(signed, NumberStyles.Float, CultureInfo.InvariantCulture, out real)) return false;
            ulong raw = single ? BitConverter.SingleToUInt32Bits((float)real) : BitConverter.DoubleToUInt64Bits(real);
            value = new() { ByteWidth = single ? 4 : 8, IsFloating = true, bits = raw, sign = sign };
            return true;
        }

        int end = literal.Length;
        while (end > 0 && literal[end - 1] is 'u' or 'U' or 'l' or 'L') end--;
        string suffix = literal[end..];
        string flags = suffix.ToUpperInvariant();
        if (flags is not ("" or "U" or "L" or "UL" or "LU" or "LL" or "ULL" or "LLU")) return false;
        string digits = literal[..end];
        if (digits.Length == 0) return false;
        bool decimalInput = !hex && !binary && (digits.Length == 1 || digits[0] != '0');
        ulong magnitude;
        if (!hex && !binary && !decimalInput)
        {
            magnitude = 0;
            foreach (char digit in digits)
            {
                if (digit is < '0' or > '7' || magnitude > ulong.MaxValue / 8) return false;
                magnitude = magnitude * 8 + (uint)(digit - '0');
            }
        }
        else if (!CodeNumberRadixMenu.TryParse(digits, out magnitude)) return false;

        bool wide = flags.Contains("LL", StringComparison.Ordinal) ||
            magnitude > (decimalInput && !flags.Contains('U') ? (ulong)int.MaxValue : uint.MaxValue);
        if (castFloat)
        {
            double real = (sign.Length != 0 ? -1.0 : 1.0) * magnitude;
            return Make(castBytes, castBytes == 4 ? BitConverter.SingleToUInt32Bits((float)real) : BitConverter.DoubleToUInt64Bits(real), true, out value);
        }
        return Make(castBytes != 0 ? castBytes : wide ? 8 : 4, sign.Length == 0 ? magnitude : unchecked(0UL - magnitude), false, out value);

        bool Make(int width, ulong raw, bool floating, out CppNumber number)
        {
            number = new() { ByteWidth = width, Magnitude = magnitude, Suffix = suffix,
                decimalLiteral = decimalInput, bits = raw, sign = sign, IsFloating = floating };
            return true;
        }
    }
}
