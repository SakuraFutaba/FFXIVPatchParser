using System.Windows;
using System.Windows.Documents;
using System.Windows.Media.TextFormatting;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace FFXIVPatchParser.Desktop;

public sealed partial class CppCodeEditor
{
    private ReferenceLensGenerator? referenceLens;

    internal AssemblySyntaxText? ReferenceLens => referenceLens?.Label;

    internal void SetReferenceLens(int declarationLine, int? count)
    {
        if (referenceLens == null)
        {
            if (count == null || declarationLine < 0) return;
            referenceLens = new ReferenceLensGenerator();
            TextArea.TextView.ElementGenerators.Insert(0, referenceLens);
        }
        referenceLens.SetDeclaration(this, declarationLine, count);
    }

    private sealed class ReferenceLensGenerator : VisualLineElementGenerator
    {
        private int line = -1;
        private int? count;

        internal AssemblySyntaxText Label { get; } = new();

        internal void SetDeclaration(CppCodeEditor editor, int nextLine, int? nextCount)
        {
            if (line == nextLine && count == nextCount) return;
            int previous = line;
            line = nextLine;
            if (count != nextCount)
            {
                count = nextCount;
                Label.Segments = count is int references
                    ? [new($"{references:N0} 处引用", ClientInstructionTokenKind.ReferenceCount)] : null;
            }
            Redraw(previous);
            if (line != previous) Redraw(line);

            void Redraw(int number)
            {
                if (number >= 0 && number < editor.Document.LineCount)
                    editor.TextArea.TextView.Redraw(editor.Document.GetLineByNumber(number + 1));
            }
        }

        public override int GetFirstInterestedOffset(int startOffset)
        {
            var row = CurrentContext.VisualLine.FirstDocumentLine;
            return count != null && row.LineNumber == line + 1 && startOffset == row.Offset ? startOffset : -1;
        }

        public override VisualLineElement ConstructElement(int offset)
        {
            var row = CurrentContext.VisualLine.FirstDocumentLine;
            var indent = TextUtilities.GetWhitespaceAfter(CurrentContext.Document, row.Offset);
            return new ReferenceLensLine(CurrentContext.Document.GetText(indent), Label);
        }
    }

    // CodeLens 是声明上方的一行视觉内容，不占用文档行号或文本偏移。
    private sealed class ReferenceLensLine(string indent, AssemblySyntaxText label) : VisualLineElement(indent.Length + 2, 0)
    {
        public override bool HandlesLineBorders => true;

        public override int GetNextCaretPosition(int visualColumn, LogicalDirection direction, CaretPositioningMode mode) => -1;

        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
        {
            int index = startVisualColumn - VisualColumn;
            if (index < indent.Length) return new TextCharacters(indent, index, indent.Length - index, TextRunProperties);
            return index == indent.Length ? new InlineObjectRun(1, TextRunProperties, label) : new TextEndOfLine(1);
        }
    }
}
