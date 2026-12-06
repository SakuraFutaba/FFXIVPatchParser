using ICSharpCode.AvalonEdit.Document;

namespace FFXIVPatchParser.Desktop;

public sealed partial class CppCodeEditor
{
    private WordHighlight? GetWordHighlight()
    {
        if (!TextArea.Selection.IsEmpty)
        {
            const int maxSelectionLength = 200;
            if (TextArea.Selection.SurroundingSegment is not { Length: > 0 and <= maxSelectionLength } selection ||
                selection.EndOffset > Document.GetLineByOffset(selection.Offset).EndOffset) return null;

            string value = Document.GetText(selection);
            if (string.IsNullOrWhiteSpace(value)) return null;
            var comparison = documentFind.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            // 查找栏已绘制同一组匹配时，保留查找栏的颜色。
            if (!documentFind.IsClosed && !documentFind.UseRegex && string.Equals(value, documentFind.SearchPattern, comparison))
                return null;
            return new WordHighlight(selection.Offset, value, comparison, documentFind.WholeWords, FromSelection: true);
        }

        int caret = CaretOffset;
        var line = Document.GetLineByOffset(caret);
        int start = caret;
        int end = caret;
        while (start > line.Offset && IsIdentifierCharacter(Document.GetCharAt(start - 1))) start--;
        while (end < line.EndOffset && IsIdentifierCharacter(Document.GetCharAt(end))) end++;
        if (end == start || char.IsDigit(Document.GetCharAt(start))) return null;

        return new WordHighlight(start, Document.GetText(start, end - start), StringComparison.Ordinal,
            WholeWord: true, FromSelection: false);
    }

    private static bool IsIdentifierCharacter(char value) => char.IsLetterOrDigit(value) || value == '_';

    private readonly record struct WordHighlight(int Offset, string Text, StringComparison Comparison, bool WholeWord, bool FromSelection)
    {
        internal IEnumerable<int> OtherOffsets(string line, int lineOffset)
        {
            int next = 0;
            while (next <= line.Length - Text.Length)
            {
                int start = line.IndexOf(Text, next, Comparison);
                if (start < 0) yield break;
                int end = start + Text.Length;
                bool atBoundary = !WholeWord ||
                    (start == 0 || !IsIdentifierCharacter(line[start - 1])) &&
                    (end == line.Length || !IsIdentifierCharacter(line[end]));
                if (atBoundary && (lineOffset + end <= Offset || lineOffset + start >= Offset + Text.Length))
                    yield return lineOffset + start;
                next = atBoundary ? end : start + 1;
            }
        }
    }
}
