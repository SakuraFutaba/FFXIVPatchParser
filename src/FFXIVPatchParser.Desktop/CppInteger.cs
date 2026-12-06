namespace FFXIVPatchParser.Desktop;

internal sealed class CppInteger(int start, int length, ulong magnitude, string suffix, bool decimalLiteral)
{
    public int Start { get; set; } = start;
    public int Length { get; set; } = length;
    public int OriginalLength { get; } = length;

    public ulong Magnitude => magnitude;
    public string Suffix => suffix;

    public string Format(CodeNumberRadix radix)
    {
        string displaySuffix = suffix;
        string flags = suffix.ToUpperInvariant();
        // Windows x64 下 int 和 long 都是 32 位。换进制时保留原常量推断出的符号和宽度。
        if (!decimalLiteral && radix == CodeNumberRadix.Decimal && !flags.Contains('U') &&
            (magnitude > long.MaxValue || magnitude is > int.MaxValue and <= uint.MaxValue && flags is "" or "L"))
            displaySuffix += "U";
        if (decimalLiteral && radix != CodeNumberRadix.Decimal && magnitude is > int.MaxValue and <= uint.MaxValue && flags is "" or "L")
            displaySuffix = flags.Length == 0 ? "LL" : suffix + suffix;
        return CodeNumberRadixMenu.Format(magnitude, radix) + displaySuffix;
    }

    public static bool HasUnaryMinus(ReadOnlySpan<char> before)
    {
        before = before.TrimEnd();
        if (before.IsEmpty || before[^1] != '-') return false;
        var prefix = before[..^1].TrimEnd();
        if (prefix.IsEmpty || "(=,:[{?+*/%&|!~<>".Contains(prefix[^1])) return true;
        int start = prefix.Length;
        while (start > 0 && (char.IsLetterOrDigit(prefix[start - 1]) || prefix[start - 1] == '_')) start--;
        return prefix[start..] is "return" or "case" or "throw";
    }

    public static bool TryParse(int start, string text, out CppInteger value)
    {
        value = null!;
        int end = text.Length;
        while (end > 0 && text[end - 1] is 'u' or 'U' or 'l' or 'L') end--;
        string suffix = text[end..];
        if (suffix.ToUpperInvariant() is not ("" or "U" or "L" or "UL" or "LU" or "LL" or "ULL" or "LLU")) return false;
        string digits = text[..end].Replace("'", "");
        bool hex = digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        bool binary = digits.StartsWith("0b", StringComparison.OrdinalIgnoreCase);
        ulong magnitude;
        if (!hex && !binary && digits.Length > 1 && digits[0] == '0')
        {
            magnitude = 0;
            foreach (char digit in digits)
            {
                if (digit is < '0' or > '7' || magnitude > ulong.MaxValue / 8) return false;
                magnitude = magnitude * 8 + (uint)(digit - '0');
            }
        }
        else if (!CodeNumberRadixMenu.TryParse(digits, out magnitude)) return false;
        value = new(start, text.Length, magnitude, suffix, !hex && !binary && (digits.Length == 1 || digits[0] != '0'));
        return true;
    }
}
