using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace FFXIVPatchParser.Desktop;

public sealed partial class CppCodeEditor
{
    private (int Start, int Length) hoverRange;
    private readonly CppBracketIndex brackets = new();

    private void InitializeVisuals()
    {
        PreviewKeyDown += (sender, e) =>
        {
            if (!TextArea.IsKeyboardFocusWithin || IsDocumentFindFocused ||
                e.Key is not (Key.OemPipe or Key.OemBackslash) ||
                e.KeyboardDevice.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift)) return;
            brackets.Ensure(Document);
            if (!brackets.TryMatch(CaretOffset, out _, out int target)) return;

            Select(target, 0);
            TextArea.Caret.BringCaretToView();
            e.Handled = true;
        };
        var view = TextArea.TextView;
        Options.HighlightCurrentLine = true;
        view.CurrentLineBackground = CodeEditorPalette.CurrentLineBackground;
        view.CurrentLineBorder = new Pen(CodeEditorPalette.CurrentLineBorder, 2);
        TextArea.SelectionForeground = null;
        TextArea.SelectionBorder = null;
        TextArea.SelectionCornerRadius = 3;
        void UpdateSelectionBrush() => TextArea.SelectionBrush = TextArea.IsKeyboardFocusWithin
            ? CodeEditorPalette.Selection : CodeEditorPalette.InactiveSelection;
        UpdateSelectionBrush();
        TextArea.IsKeyboardFocusWithinChanged += (_, _) =>
        {
            UpdateSelectionBrush();
            view.InvalidateLayer(KnownLayer.Background);
        };
        TextArea.SelectionChanged += (_, _) =>
        {
            Options.HighlightCurrentLine = TextArea.Selection.IsEmpty;
            view.InvalidateLayer(KnownLayer.Background);
        };
        TextArea.Caret.PositionChanged += (_, _) => view.InvalidateLayer(KnownLayer.Background);
        TextChanged += (_, _) => hoverRange = default;
        view.BackgroundRenderers.Add(new IndentRainbowRenderer(this));
        view.BackgroundRenderers.Add(new SymbolRenderer(this));
        view.LineTransformers.Add(new BracketColors(this));
        Loaded += (_, _) => { EditorVisualPreferences.Changed += RefreshColors; RefreshColors(); };
        Unloaded += (_, _) => EditorVisualPreferences.Changed -= RefreshColors;
    }

    private void RefreshColors() => TextArea.TextView.Redraw();
    internal void SetHoverRange(int start, int length)
    {
        if (hoverRange == (start, length)) return;
        hoverRange = (start, length);
        TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    }

    private sealed class SymbolRenderer(CppCodeEditor editor) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;
        private readonly Pen border = new(CodeEditorPalette.BracketBorder, 1);
        public void Draw(TextView view, DrawingContext dc)
        {
            if (!view.VisualLinesValid || view.VisualLines.Count == 0) return;
            void Paint((int Start, int Length) range, Brush brush, Pen? pen)
            {
                if (range.Length <= 0 || range.Start < 0 || range.Start > editor.Document.TextLength - range.Length) return;
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(view, new TextSegment { StartOffset = range.Start, Length = range.Length }))
                    dc.DrawRectangle(brush, pen, rect);
            }
            var highlight = editor.GetWordHighlight();
            if (highlight is not { FromSelection: false } word || editor.hoverRange != (word.Offset, word.Text.Length))
                Paint(editor.hoverRange, CodeEditorPalette.Hover, null);
            if (highlight is { } match)
            {
                var brush = match.FromSelection ? CodeEditorPalette.SelectionMatch : CodeEditorPalette.Symbol;
                foreach (var line in view.VisualLines)
                {
                    var row = line.FirstDocumentLine;
                    if (row.Length < match.Text.Length) continue;
                    foreach (int occurrence in match.OtherOffsets(editor.Document.GetText(row), row.Offset))
                        Paint((occurrence, match.Text.Length), brush, null);
                }
                if (!match.FromSelection)
                    Paint((match.Offset, match.Text.Length), CodeEditorPalette.Selection, null);
            }
            if (!editor.TextArea.Selection.IsEmpty) return;
            editor.brackets.Ensure(editor.Document);
            if (!editor.TextArea.IsKeyboardFocusWithin || !editor.brackets.TryMatch(editor.CaretOffset, out int offset, out int other)) return;
            Paint((offset, 1), CodeEditorPalette.BracketBackground, border);
            Paint((other, 1), CodeEditorPalette.BracketBackground, border);
        }
    }

    private sealed class BracketColors(CppCodeEditor editor) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            var index = editor.brackets;
            index.Ensure(editor.Document);
            int i = index.Offsets.BinarySearch(line.Offset);
            if (i < 0) i = ~i;
            for (; i < index.Offsets.Count && index.Offsets[i] < line.EndOffset; i++)
            {
                int offset = index.Offsets[i];
                var brush = CodeEditorPalette.Rainbow[index.Depths[i] % CodeEditorPalette.Rainbow.Length];
                ChangeLinePart(offset, offset + 1, e => e.TextRunProperties.SetForegroundBrush(brush));
            }
        }
    }
}
