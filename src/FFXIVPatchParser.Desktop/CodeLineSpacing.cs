using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace FFXIVPatchParser.Desktop;

internal sealed class CodeLineSpacing(TextEditor editor) : VisualLineElementGenerator
{
    public override int GetFirstInterestedOffset(int startOffset)
    {
        var endOffset = CurrentContext.VisualLine.FirstDocumentLine.EndOffset;
        return startOffset <= endOffset ? endOffset : -1;
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        var view = CurrentContext.TextView;
        double height = (double)editor.GetValue(FontPreferences.EditorLineHeightProperty);
        double extra = height - view.DefaultLineHeight;
        return extra > 0 ? new SpacingElement(height, view.DefaultBaseline + extra / 2) : null;
    }

    // AvalonEdit 按字体的自然行高排版。行尾的零宽元素撑开行距，保留原文和光标落点。
    private sealed class SpacingElement(double height, double baseline) : VisualLineElement(1, 0)
    {
        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) =>
            new SpacingRun(TextRunProperties, height, baseline);

        public override bool IsWhitespace(int visualColumn) => true;

        public override int GetNextCaretPosition(int visualColumn, LogicalDirection direction, CaretPositioningMode mode) =>
            (direction == LogicalDirection.Backward ? visualColumn > VisualColumn : visualColumn < VisualColumn)
                ? VisualColumn : -1;

        public override bool HandlesLineBorders => true;
    }

    private sealed class SpacingRun(TextRunProperties properties, double height, double baseline) : TextEmbeddedObject
    {
        private static readonly CharacterBufferReference Buffer = new("\uFFFC", 0);

        public override CharacterBufferReference CharacterBufferReference => Buffer;
        public override int Length => 1;
        public override TextRunProperties Properties => properties;
        public override LineBreakCondition BreakBefore => LineBreakCondition.BreakRestrained;
        public override LineBreakCondition BreakAfter => LineBreakCondition.BreakRestrained;
        public override bool HasFixedSize => true;
        public override TextEmbeddedObjectMetrics Format(double remainingParagraphWidth) => new(0, height, baseline);
        public override Rect ComputeBoundingBox(bool rightToLeft, bool sideways) => Rect.Empty;
        public override void Draw(DrawingContext drawingContext, Point origin, bool rightToLeft, bool sideways) { }
    }
}
