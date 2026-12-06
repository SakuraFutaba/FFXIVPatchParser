using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Rendering;

namespace FFXIVPatchParser.Desktop;

public sealed class CppCodeEditor : TextEditor
{
    private static readonly Lazy<IHighlightingDefinition> CppSyntax = new(LoadSyntax);
    private static readonly Brush LinkedBackground = FreezeBrush(0xDFEBFC);
    private string[] code = [];
    private readonly Dictionary<int, List<CppInteger>> integers = [];
    private readonly Dictionary<int, string> originalNumberLines = [];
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

    public int CaretLine => code.Length == 0 ? -1 : TextArea.Caret.Line - 1;
    internal string? CodeLine(int line) => (uint)line < (uint)code.Length ? code[line] : null;
    public int LinkedLine { get; private set; } = -1;

    public int GetLineFromPoint(Point point)
    {
        var view = TextArea.TextView;
        var local = TranslatePoint(point, view);
        if (!view.VisualLinesValid || local.Y < 0 || local.Y >= view.ActualHeight) return -1;
        int line = (view.GetVisualLineFromVisualTop(local.Y + view.VerticalOffset)?.FirstDocumentLine.LineNumber ?? 0) - 1;
        return line < code.Length ? line : -1;
    }

    internal bool TryCodeLocation(Point point, out int line, out int column, out string text)
    {
        line = column = -1;
        text = "";
        var view = TextArea.TextView;
        if (!view.VisualLinesValid || !new Rect(view.RenderSize).Contains(point) ||
            view.GetPositionFloor(point + view.ScrollOffset) is not { } position) return false;
        line = position.Line - 1;
        if ((uint)line >= (uint)code.Length) return false;
        text = code[line];
        column = position.Column - 1;
        return (uint)column < (uint)text.Length;
    }

    internal Rect GetCodeSpanBounds(int line, int start, int length)
    {
        var view = TextArea.TextView;
        var from = view.GetVisualPosition(new TextViewPosition(line + 1, start + 1), VisualYPosition.LineTop) - view.ScrollOffset;
        var to = view.GetVisualPosition(new TextViewPosition(line + 1, start + length + 1), VisualYPosition.LineBottom) - view.ScrollOffset;
        return Rect.Intersect(new Rect(from, to), new Rect(view.RenderSize));
    }

    internal static TextBlock HighlightFragment(string text, int namedStart = 0, string? namedColor = null)
    {
        using var highlighter = new DocumentHighlighter(new TextDocument(text), CppSyntax.Value);
        var highlighting = highlighter.HighlightLine(1).ToRichTextModel();
        if (namedColor != null && CppSyntax.Value.GetNamedColor(namedColor) is { } color)
            highlighting.SetHighlighting(namedStart, text.Length - namedStart, color);
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.FontFamilyProperty, "DisassemblyFont");
        block.SetResourceReference(TextBlock.FontSizeProperty, "DisassemblyFontSize");
        block.SetResourceReference(TextBlock.FontWeightProperty, "DisassemblyFontWeight");
        FontPreferences.SetUseDisassemblyTypography(block, true);
        block.Inlines.AddRange(new RichText(text, highlighting).CreateRuns());
        return block;
    }

    internal Dictionary<int, string> SetCodeLines(IReadOnlyList<string> lines, Func<ulong, bool>? isImageAddress = null)
    {
        var sourceComments = new Dictionary<int, string>();
        integers.Clear();
        originalNumberLines.Clear();
        code = CppNumericDisplay.Format(lines, isImageAddress, sourceComments, (line, start, text) =>
        {
            if (!CppInteger.TryParse(start, text, out var number)) return;
            if (!integers.TryGetValue(line, out var values)) integers[line] = values = [];
            values.Add(number);
        });
        comments.Clear();
        LinkedLine = -1;
        Text = string.Join('\n', code);
        return sourceComments;
    }

    internal CppInteger? IntegerAt(int line, int column) => integers.TryGetValue(line, out var values)
        ? values.FirstOrDefault(value => column >= value.Start && column < value.Start + value.Length) : null;

    internal int IntegerOrdinal(int line, CppInteger number) => integers[line].IndexOf(number);

    internal void RestoreRadices(IReadOnlyDictionary<(int Line, int Ordinal), CodeNumberRadix> saved)
    {
        foreach (var ((line, ordinal), radix) in saved)
            if (integers.TryGetValue(line, out var values) && (uint)ordinal < (uint)values.Count)
                ChangeRadix(line, values[ordinal], radix);
    }

    internal void ChangeRadix(int line, CppInteger value, CodeNumberRadix radix)
    {
        if (!integers.TryGetValue(line, out var values) || !values.Contains(value)) return;
        string replacement = value.Format(radix);
        originalNumberLines.TryAdd(line, code[line]);
        int difference = replacement.Length - value.Length;
        var row = Document.GetLineByNumber(line + 1);
        code[line] = code[line].Remove(value.Start, value.Length).Insert(value.Start, replacement);
        Document.Replace(row.Offset + value.Start, value.Length, replacement);
        Document.UndoStack.ClearAll();
        value.Length = replacement.Length;
        foreach (var other in values)
            if (other.Start > value.Start) other.Start += difference;
    }

    internal (string Text, int Column)? OriginalNumberLocation(int line, int column)
    {
        if (!originalNumberLines.TryGetValue(line, out var original)) return null;
        int shift = 0;
        foreach (var number in integers[line])
        {
            if (column < number.Start) break;
            if (column < number.Start + number.Length)
                return (original, number.Start - shift + Math.Min(column - number.Start, number.OriginalLength - 1));
            shift += number.Length - number.OriginalLength;
        }
        return (original, column - shift);
    }

    public void SetLineComments(IReadOnlyDictionary<int, string> notes)
    {
        var updated = new Dictionary<int, string>();
        foreach (var (line, text) in notes)
        {
            if (line < 0 || line >= code.Length || string.IsNullOrWhiteSpace(text)) continue;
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
                var prefix = string.IsNullOrWhiteSpace(code[line]) ? "// " : "  // ";
                var suffix = updated.TryGetValue(line, out var note) ? prefix + note : "";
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
        if (line < 0 || line >= code.Length) return;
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
