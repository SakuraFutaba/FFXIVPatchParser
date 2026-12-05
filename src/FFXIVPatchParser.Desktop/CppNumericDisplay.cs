using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FFXIVPatchParser.Desktop;

internal static partial class CppNumericDisplay
{
    internal static string[] Format(IReadOnlyList<string> lines, Func<ulong, bool>? isImageAddress)
    {
        string? terminator = null;
        var result = new string[lines.Count];
        for (int i = 0; i < lines.Count; i++)
            result[i] = FormatLine(lines[i], isImageAddress, ref terminator);
        return result;
    }

    private static string FormatLine(string line, Func<ulong, bool>? isImageAddress, ref string? terminator)
    {
        StringBuilder? formatted = null;
        int unchanged = 0;
        for (int position = 0; position < line.Length;)
        {
            if (terminator != null)
            {
                int end = line.IndexOf(terminator, position, StringComparison.Ordinal);
                if (end < 0) break;
                position = end + terminator.Length;
                terminator = null;
                continue;
            }

            int start = position;
            char first = line[position++];
            if (first == '/' && position < line.Length)
            {
                if (line[position] == '/') break;
                if (line[position] == '*')
                {
                    position++;
                    terminator = "*/";
                    continue;
                }
            }
            if (first is '"' or '\'')
            {
                while (position < line.Length)
                {
                    char character = line[position++];
                    if (character == first) break;
                    if (character == '\\' && position < line.Length) position++;
                }
                continue;
            }
            if (first == '_' || char.IsLetter(first))
            {
                while (position < line.Length && IsIdentifierPart(line[position])) position++;
                if (line.AsSpan(start, position - start) is "R" or "u8R" or "uR" or "UR" or "LR" &&
                    position < line.Length && line[position] == '"')
                {
                    int delimiter = position + 1;
                    int opening = line.IndexOf('(', delimiter, Math.Min(17, line.Length - delimiter));
                    if (opening >= 0)
                    {
                        terminator = ")" + line[delimiter..opening] + "\"";
                        position = opening + 1;
                    }
                }
                continue;
            }
            if (!char.IsAsciiDigit(first) && !(first == '.' && position < line.Length && char.IsAsciiDigit(line[position])))
                continue;

            while (position < line.Length &&
                   (IsIdentifierPart(line[position]) || line[position] is '.' or '\'' ||
                    line[position] is '+' or '-' && line[position - 1] is 'e' or 'E' or 'p' or 'P'))
                position++;
            var token = line.AsSpan(start, position - start);
            var replacement = FormatInteger(line.AsSpan(0, start), token, isImageAddress);
            if (replacement == null || token.SequenceEqual(replacement)) continue;
            formatted ??= new StringBuilder(line.Length);
            formatted.Append(line, unchanged, start - unchanged);
            formatted.Append(replacement);
            unchanged = position;
        }
        return formatted?.Append(line, unchanged, line.Length - unchanged).ToString() ?? line;
    }

    private static bool IsIdentifierPart(char character) => char.IsLetterOrDigit(character) ||
        character == '_' || char.GetUnicodeCategory(character) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

    private static string? FormatInteger(ReadOnlySpan<char> before, ReadOnlySpan<char> text, Func<ulong, bool>? isImageAddress)
    {
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        int prefix = hex ? 2 : 0;
        int afterDigits = prefix;
        while (afterDigits < text.Length &&
               (text[afterDigits] == '\'' || (hex ? char.IsAsciiHexDigit(text[afterDigits]) : char.IsAsciiDigit(text[afterDigits]))))
            afterDigits++;
        if (afterDigits == prefix || !hex && afterDigits > 1 && text[0] == '0') return null;
        var suffix = text[afterDigits..];
        string flags = suffix.ToString().ToUpperInvariant();
        if (flags is not ("" or "U" or "L" or "UL" or "LU" or "LL" or "ULL" or "LLU")) return null;
        var digits = text[prefix..afterDigits];
        if (digits.Contains('\'')) digits = digits.ToString().Replace("'", "", StringComparison.Ordinal);
        if (!ulong.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
            return null;

        if (value == 0xE0000000 && flags is "" or "U") return "0xE0000000";
        if (value == 0xE0000000 || isImageAddress?.Invoke(value) == true || PointerCast().IsMatch(before))
            return $"0x{value:X}{suffix}";
        if (!hex) return null;

        // 十六进制常量的类型候选包含无符号整数。转十进制时为受影响的值补 U，保留 x64 Windows 的类型推断。
        bool requiresUnsigned = !flags.Contains('U') &&
            (value > long.MaxValue || value is > int.MaxValue and <= uint.MaxValue && flags is "" or "L");
        return value.ToString(CultureInfo.InvariantCulture) + suffix.ToString() + (requiresUnsigned ? "U" : "");
    }

    [GeneratedRegex(@"(?:\(\s*[\w:<>]+(?:\s+[\w:<>]+)*\s*\*+(?:\s+(?:const|volatile))?\s*\)|(?:reinterpret_cast|static_cast|const_cast)\s*<\s*[\w:<>]+(?:\s+[\w:<>]+)*\s*\*+\s*>\s*\()\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PointerCast();
}
