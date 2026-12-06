using ICSharpCode.AvalonEdit.Document;

namespace FFXIVPatchParser.Desktop;

internal sealed class CppBracketIndex
{
    private readonly List<int> enclosingAfter = [];
    private readonly Dictionary<int, int> parents = [];
    private ITextSourceVersion? version;
    internal List<int> Offsets { get; } = [];
    internal List<int> Depths { get; } = [];
    internal Dictionary<int, int> Pairs { get; } = [];

    internal bool TryMatch(int caret, out int offset, out int other)
    {
        offset = caret;
        if (Pairs.TryGetValue(offset, out other) || Pairs.TryGetValue(--offset, out other)) return true;
        int i = Offsets.BinarySearch(caret);
        if (i < 0) i = ~i - 1;
        offset = i >= 0 ? enclosingAfter[i] : -1;
        while (offset >= 0)
        {
            if (Pairs.TryGetValue(offset, out other)) return true;
            offset = parents[offset];
        }
        return false;
    }
    private static bool IsDigitSeparator(string text, int offset)
    {
        if (offset + 1 >= text.Length || !char.IsAsciiHexDigit(text[offset + 1])) return false;
        int start = offset;
        while (start > 0 && (char.IsAsciiLetterOrDigit(text[start - 1]) || text[start - 1] is '_' or '\'')) start--;
        return start < offset && char.IsAsciiDigit(text[start]);
    }
    private static int EscapeEnd(string text, int slash)
    {
        int escaped = slash + 1;
        return escaped + 1 < text.Length && text[escaped] == '\r' && text[escaped + 1] == '\n'
            ? escaped + 1 : escaped;
    }
    internal void Ensure(TextDocument document)
    {
        if (ReferenceEquals(version, document.Version)) return;
        version = document.Version;
        enclosingAfter.Clear();
        parents.Clear();
        Offsets.Clear();
        Depths.Clear();
        Pairs.Clear();
        var stack = new Stack<(char Closer, int Offset)>();
        string text = document.Text;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            char next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '/' && next == '/')
            {
                for (i += 2; i < text.Length; i++)
                {
                    if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '\r' or '\n')
                        i = EscapeEnd(text, i);
                    else if (text[i] is '\r' or '\n') break;
                }
                continue;
            }
            if (c == '/' && next == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) break;
                i = end + 1;
                continue;
            }
            if (c == 'R' && next == '"')
            {
                int open = i + 2;
                while (open < text.Length && open - i <= 18 && text[open] is not ('(' or ')' or '\\') && !char.IsWhiteSpace(text[open])) open++;
                if (open < text.Length && open - i <= 18 && text[open] == '(')
                {
                    string terminator = ")" + text[(i + 2)..open] + "\"";
                    int end = text.IndexOf(terminator, open + 1, StringComparison.Ordinal);
                    if (end < 0) break;
                    i = end + terminator.Length - 1;
                    continue;
                }
            }
            if (c is '"' or '\'')
            {
                if (c == '\'' && i > 0 && IsDigitSeparator(text, i)) continue;
                for (i++; i < text.Length; i++)
                {
                    if (text[i] == '\\') { i = EscapeEnd(text, i); continue; }
                    if (text[i] == c || text[i] is '\r' or '\n') break;
                }
                continue;
            }
            char closer = c switch { '(' => ')', '[' => ']', '{' => '}', _ => '\0' };
            int depth;
            if (closer != '\0')
            {
                depth = stack.Count;
                parents[i] = stack.TryPeek(out var parent) ? parent.Offset : -1;
                stack.Push((closer, i));
            }
            else if (stack.TryPeek(out var top) && c == top.Closer)
            {
                stack.Pop();
                depth = stack.Count;
                Pairs[top.Offset] = i;
                Pairs[i] = top.Offset;
            }
            else continue;
            enclosingAfter.Add(stack.TryPeek(out var enclosing) ? enclosing.Offset : -1);
            Offsets.Add(i);
            Depths.Add(depth);
        }
    }
}
