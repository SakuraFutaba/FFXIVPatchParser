using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FFXIVPatchParser.Desktop;

internal static partial class CppNumericDisplay
{
    internal static string[] Format(IReadOnlyList<string> lines, Func<ulong, bool>? isImageAddress,
        Dictionary<int, string> comments, Action<int, int, string>? collect = null)
    {
        string? terminator = null;
        var result = new string[lines.Count];
        for (int i = 0; i < lines.Count; i++)
        {
            result[i] = FormatLine(lines[i], isImageAddress, ref terminator, out string? comment, i, collect);
            if (comment != null) comments.Add(i, comment);
        }
        return result;
    }

    private static string FormatLine(string line, Func<ulong, bool>? isImageAddress, ref string? terminator,
        out string? comment, int lineIndex, Action<int, int, string>? collect)
    {
        comment = null;
        StringBuilder? formatted = null;
        int unchanged = 0;
        int codeEnd = line.Length;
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
                if (line[position] == '/')
                {
                    var content = line.AsSpan(position + 1).Trim();
                    if (!content.IsEmpty)
                    {
                        comment = content.ToString();
                        codeEnd = line.AsSpan(0, start).TrimEnd().Length;
                        if (codeEnd == 0) codeEnd = start;
                    }
                    break;
                }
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
            var replacement = FormatInteger(line.AsSpan(0, start), token, line.AsSpan(position), isImageAddress);
            collect?.Invoke(lineIndex, (formatted?.Length ?? 0) + start - unchanged, replacement ?? token.ToString());
            if (replacement == null || token.SequenceEqual(replacement)) continue;
            formatted ??= new StringBuilder(line.Length);
            formatted.Append(line, unchanged, start - unchanged);
            formatted.Append(replacement);
            unchanged = position;
        }
        return formatted?.Append(line, unchanged, codeEnd - unchanged).ToString() ?? line[..codeEnd];
    }

    private static bool IsIdentifierPart(char character) => char.IsLetterOrDigit(character) ||
        character == '_' || char.GetUnicodeCategory(character) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

    private static string? FormatInteger(ReadOnlySpan<char> before, ReadOnlySpan<char> text, ReadOnlySpan<char> after,
        Func<ulong, bool>? isImageAddress)
    {
        if (!CppInteger.TryParse(0, text.ToString(), out var number)) return null;
        ulong value = number.Magnitude;
        if (value == 0xE0000000 && number.Suffix is "" or "u" or "U") return "0xE0000000";
        if (value == 0xE0000000 || isImageAddress?.Invoke(value) == true || PointerCast().IsMatch(before))
            return number.Format(CodeNumberRadix.Hexadecimal);
        if (IsBitMaskOperand(before, after)) return number.Format(CodeNumberRadix.Binary);
        return number.Format(value >= CodeNumberRadixMenu.LargeConstantThreshold
            ? CodeNumberRadix.Hexadecimal : CodeNumberRadix.Decimal);
    }

    private static bool IsBitMaskOperand(ReadOnlySpan<char> before, ReadOnlySpan<char> after)
    {
        before = before.TrimEnd();
        after = after.TrimStart();
        if (after.Length > 0 && after[0] is '&' or '|' or '^' && (after.Length == 1 || after[1] != after[0]) &&
            (before.IsEmpty || "(=,[{?:".Contains(before[^1]) || before.EndsWith("return", StringComparison.Ordinal))) return true;
        if (!after.IsEmpty && !");,]}&|^".Contains(after[0]) && !after.StartsWith("//", StringComparison.Ordinal)) return false;
        if (before.EndsWith("~", StringComparison.Ordinal)) return true;
        if (!before.IsEmpty && before[^1] == '=')
        {
            if (FlagAssignment().IsMatch(before)) return true;
            before = before[..^1].TrimEnd();
        }
        return !before.IsEmpty && before[^1] is '&' or '|' or '^' &&
            (before.Length == 1 || before[^2] != before[^1]);
    }

    [GeneratedRegex(@"\b(?:[A-Za-z_]\w*)?(?:mask|flags?)\s*=\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FlagAssignment();

    [GeneratedRegex(@"(?:\(\s*[\w:<>]+(?:\s+[\w:<>]+)*\s*\*+(?:\s+(?:const|volatile))?\s*\)|(?:reinterpret_cast|static_cast|const_cast)\s*<\s*[\w:<>]+(?:\s+[\w:<>]+)*\s*\*+\s*>\s*\()\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PointerCast();
}
