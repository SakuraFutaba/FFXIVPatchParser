using System.Windows;
using System.Windows.Media;
using System.Xml;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Rendering;

namespace FFXIVPatchParser.Desktop;

public sealed class CppCodeEditor : TextEditor
{
    private static readonly Lazy<IHighlightingDefinition> CppSyntax = new(LoadSyntax);
    private static readonly Brush LinkedBackground = FreezeBrush(0xDFEBFC);
    private IReadOnlyList<string> code = [];
    private Dictionary<int, string> comments = [];

    public CppCodeEditor()
    {
        IsReadOnly = true;
        ShowLineNumbers = true;
        WordWrap = false;
        FontPreferences.ApplyCppEditor(this);
        Padding = new Thickness(4, 4, 4, 4);
        BorderThickness = new Thickness(0);
        SetResourceReference(BackgroundProperty, "WorkspaceSurface");
        Foreground = Brushes.Black;
        LineNumbersForeground = FreezeBrush(0x586A80);
        SyntaxHighlighting = CppSyntax.Value;
        Options.IndentationSize = 4;
        Options.EnableTextDragDrop = false;
        Options.HighlightCurrentLine = true;
        TextArea.TextView.CurrentLineBackground = FreezeBrush(0xF3F6FA);
        TextArea.SelectionBrush = FreezeBrush(0xADD6FF);
        TextArea.TextView.BackgroundRenderers.Add(new LinkedLineRenderer(this));
    }

    public int CaretLine => code.Count == 0 ? -1 : TextArea.Caret.Line - 1;
    public int LinkedLine { get; private set; } = -1;

    public int GetLineFromPoint(Point point)
    {
        var view = TextArea.TextView;
        var local = TranslatePoint(point, view);
        if (!view.VisualLinesValid || local.Y < 0 || local.Y >= view.ActualHeight) return -1;
        int line = (view.GetVisualLineFromVisualTop(local.Y + view.VerticalOffset)?.FirstDocumentLine.LineNumber ?? 0) - 1;
        return line < code.Count ? line : -1;
    }

    internal bool TryCodeLocation(Point point, out int line, out int column, out string text)
    {
        line = column = -1;
        text = "";
        var view = TextArea.TextView;
        if (!view.VisualLinesValid || !new Rect(view.RenderSize).Contains(point) ||
            view.GetPositionFloor(point + view.ScrollOffset) is not { } position) return false;
        line = position.Line - 1;
        if ((uint)line >= (uint)code.Count) return false;
        text = code[line];
        column = position.Column - 1;
        return (uint)column < (uint)text.Length;
    }

    internal void SetCodeLines(IReadOnlyList<string> lines, Func<ulong, bool>? isImageAddress = null)
    {
        code = CppNumericDisplay.Format(lines, isImageAddress);
        comments.Clear();
        LinkedLine = -1;
        Text = string.Join('\n', code);
    }

    public void SetLineComments(IReadOnlyDictionary<int, string> notes)
    {
        var updated = new Dictionary<int, string>();
        foreach (var (line, text) in notes)
        {
            if (line < 0 || line >= code.Count || string.IsNullOrWhiteSpace(text)) continue;
            updated[line] = text.ReplaceLineEndings("  ").Trim();
        }
        var affected = comments.Keys.Union(updated.Keys)
            .Where(line => !string.Equals(comments.GetValueOrDefault(line), updated.GetValueOrDefault(line), StringComparison.Ordinal))
            .OrderDescending().ToArray();
        if (affected.Length == 0) return;

        using (Document.RunUpdate())
        {
            foreach (int line in affected)
            {
                var row = Document.GetLineByNumber(line + 1);
                int originalLength = code[line].Length;
                var suffix = updated.TryGetValue(line, out var note) ? "  // " + note : "";
                Document.Replace(row.Offset + originalLength, row.Length - originalLength, suffix);
            }
        }
        Document.UndoStack.ClearAll();
        comments = updated;
    }

    internal void SetLinkedLine(int line)
    {
        if (LinkedLine == line) return;
        LinkedLine = line;
        TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        if (line < 0 || line >= code.Count) return;
        var text = code[line].AsSpan();
        int firstCharacter = text.Length - text.TrimStart().Length;
        Select(Document.GetLineByNumber(line + 1).Offset + firstCharacter, 0);
        ScrollToLine(line + 1);
    }

    private static IHighlightingDefinition LoadSyntax()
    {
        using var stream = typeof(CppCodeEditor).Assembly.GetManifestResourceStream(
            "FFXIVPatchParser.Desktop.CppCodeHighlighting.xshd")
            ?? throw new InvalidOperationException("未找到 C++ 着色定义。");
        using var reader = XmlReader.Create(stream);
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }

    private static Brush FreezeBrush(uint rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    private sealed class LinkedLineRenderer(CppCodeEditor editor) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (editor.LinkedLine < 0 || !textView.VisualLinesValid) return;
            foreach (var line in textView.VisualLines)
            {
                if (line.FirstDocumentLine.LineNumber != editor.LinkedLine + 1) continue;
                var bounds = new Rect(0, line.VisualTop - textView.VerticalOffset, textView.ActualWidth, line.Height);
                drawingContext.DrawRectangle(LinkedBackground, null, bounds);
                break;
            }
        }
    }
}
