using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace FFXIVPatchParser.Desktop;

public sealed partial class CppCodeEditor
{
    internal const int GeneratedIndentSize = 4;

    internal static void FormatFunctionIndentation(string[] lines)
    {
        const int sourceIndentSize = 2;
        if (DetectIndentSize(lines) != sourceIndentSize) return;
        // 仅扩展已识别为两空格的块缩进，保留跨行表达式对齐及原稿的行号。
        var source = new TextDocument(string.Join('\n', lines));
        var syntax = new CppBracketIndex();
        syntax.Ensure(source);
        int nextBracket = 0, depth = 0, offset = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            string text = lines[i];
            int indent = 0;
            while (indent < text.Length && text[indent] == ' ') indent++;

            int leadingClose = nextBracket;
            while (leadingClose < syntax.Offsets.Count && syntax.Offsets[leadingClose] == offset + indent + leadingClose - nextBracket &&
                text[syntax.Offsets[leadingClose] - offset] == '}') leadingClose++;
            int levels = Math.Min(indent / sourceIndentSize, depth - (leadingClose - nextBracket));
            if (levels > 0 && indent < text.Length)
                lines[i] = new string(' ', levels * (GeneratedIndentSize - sourceIndentSize)) + text;

            int end = offset + text.Length;
            while (nextBracket < syntax.Offsets.Count && syntax.Offsets[nextBracket] < end)
            {
                char bracket = text[syntax.Offsets[nextBracket++] - offset];
                if (bracket == '{') depth++;
                else if (bracket == '}') depth--;
            }
            offset = end + 1;
        }
    }

    private sealed class IndentRainbowRenderer(CppCodeEditor editor) : IBackgroundRenderer
    {
        private static readonly Brush[] Colors =
        [
            MakeBrush(18, 255, 255, 64), MakeBrush(18, 127, 255, 127),
            MakeBrush(18, 255, 127, 255), MakeBrush(18, 79, 236, 236)
        ];
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView view, DrawingContext dc)
        {
            if (!EditorVisualPreferences.RainbowIndentEnabled || !view.VisualLinesValid) return;
            var document = editor.Document;
            int tabSize = editor.Options.IndentationSize;
            foreach (var line in view.VisualLines)
            {
                var row = line.FirstDocumentLine;
                int offset = 0, start = 0, level = 0, spaces = 0;
                var textLine = line.GetTextLine(line.GetVisualColumn(0));
                double top = line.GetTextLineVisualYPosition(textLine, VisualYPosition.LineTop) - view.VerticalOffset;
                double left = 0;
                while (offset < row.Length)
                {
                    char character = document.GetCharAt(row.Offset + offset);
                    if (character is not (' ' or '\t')) break;
                    offset++;
                    if (character != '\t' && ++spaces < tabSize) continue;
                    DrawIndent(offset);
                    spaces = 0;
                }
                if (offset > start) DrawIndent(offset);

                void DrawIndent(int end)
                {
                    if (start == 0) left = X(0);
                    double right = X(end);
                    dc.DrawRectangle(Colors[level++ % Colors.Length], null, new Rect(left, top, right - left, textLine.Height));
                    start = end;
                    left = right;
                }

                double X(int column) => line.GetVisualPosition(line.GetVisualColumn(column), VisualYPosition.LineTop).X - view.HorizontalOffset;
            }
        }

        private static Brush MakeBrush(byte alpha, byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
            brush.Freeze();
            return brush;
        }
    }
}
