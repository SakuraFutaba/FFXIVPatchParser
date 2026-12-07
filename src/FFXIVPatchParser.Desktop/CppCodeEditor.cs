using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Search;

namespace FFXIVPatchParser.Desktop;

public sealed partial class CppCodeEditor : TextEditor
{
    private static readonly Lazy<IHighlightingDefinition> CppSyntax = new(LoadSyntax);
    private static readonly Brush LinkedBackground = FreezeBrush(0xDFEBFC);
    private string[] code = [];
    private readonly Dictionary<int, List<CppNumber>> numbers = [];
    private readonly Dictionary<int, string> originalNumberLines = [];
    private Dictionary<int, string> comments = [];
    private readonly SearchPanel documentFind;

    public CppCodeEditor()
    {
        IsReadOnly = true;
        ShowLineNumbers = true;
        WordWrap = false;
        FontPreferences.ApplyCppEditor(this);
        Padding = new Thickness(4, 4, 4, 4);
        BorderThickness = new Thickness(0);
        Background = CodeEditorPalette.Background;
        Foreground = CodeEditorPalette.Foreground;
        LineNumbersForeground = CodeEditorPalette.LineNumber;
        TextArea.Caret.CaretBrush = CodeEditorPalette.Caret;
        SyntaxHighlighting = CppSyntax.Value;
        Options.IndentationSize = 4;
        Options.EnableTextDragDrop = false;
        TextArea.TextView.BackgroundRenderers.Add(new LinkedLineRenderer(this));
        InitializeVisuals();
        documentFind = SearchPanel.Install(this);
        documentFind.SearchOptionsChanged += (_, _) => TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        documentFind.SetResourceReference(TemplateProperty, "CppFindTemplate");
        documentFind.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is ToggleButton &&
                InputManager.Current.MostRecentInputDevice is MouseDevice &&
                documentFind.Template.FindName("PART_searchTextBox", documentFind) is TextBox field)
                field.Focus();
        }));
        documentFind.MarkerBrush = FreezeBrush(0xF8D797);
        documentFind.Localization = new FindLocalization();
        IsVisibleChanged += (_, e) => { if (e.NewValue is false) documentFind.Close(); };
    }

    public int CaretLine => code.Length == 0 ? -1 : TextArea.Caret.Line - 1;
    internal string? CodeLine(int line) => (uint)line < (uint)code.Length ? code[line] : null;
    public int LinkedLine { get; private set; } = -1;
    internal bool IsDocumentFindFocused => documentFind.IsKeyboardFocusWithin;

    internal bool TryOpenDocumentFind()
    {
        if (!IsVisible || (!IsKeyboardFocusWithin && !IsDocumentFindFocused)) return false;
        if (!IsDocumentFindFocused && SelectedText is { Length: > 0 } text && text.AsSpan().IndexOfAny('\r', '\n') < 0)
            documentFind.SearchPattern = documentFind.UseRegex ? System.Text.RegularExpressions.Regex.Escape(text) : text;
        documentFind.Open();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (IsVisible && !documentFind.IsClosed) documentFind.Reactivate();
        });
        return true;
    }

    private sealed class FindLocalization : ICSharpCode.AvalonEdit.Search.Localization
    {
        public override string MatchCaseText => "区分大小写";
        public override string MatchWholeWordsText => "全字匹配";
        public override string UseRegexText => "使用正则表达式";
        public override string FindNextText => "下一项 (F3)";
        public override string FindPreviousText => "上一项 (Shift+F3)";
        public override string ErrorText => "表达式无效";
        public override string NoMatchesFoundText => "无匹配项";
    }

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

    private static int DetectIndentSize(IEnumerable<string> lines)
    {
        int[] votes = new int[9];
        int previous = 0;
        bool previousOpensBlock = false;
        foreach (string line in lines)
        {
            var content = line.AsSpan().TrimStart();
            if (content.IsEmpty || content.StartsWith("//") || content.StartsWith("/*") ||
                content.StartsWith("*") || content.StartsWith("#")) continue;
            int indent = line.Length - content.Length;
            int delta = indent - previous;
            if (previousOpensBlock && delta is 2 or 4 or 8 && !line.AsSpan(0, indent).Contains('\t'))
                votes[delta]++;
            previous = indent;
            int comment = content.IndexOf("//");
            if (comment >= 0) content = content[..comment];
            previousOpensBlock = content.TrimEnd().EndsWith("{");
        }
        int best = 4;
        foreach (int width in new[] { 2, 8 })
            if (votes[width] > votes[best]) best = width;
        return best;
    }
    private CppParameterColorizer? parameterColorizer;

    internal Dictionary<int, string> SetCodeLines(IReadOnlyList<string> lines, Func<ulong, bool>? isImageAddress = null,
        int? indentationSize = null)
    {
        var sourceComments = new Dictionary<int, string>();
        numbers.Clear();
        originalNumberLines.Clear();
        code = CppNumericDisplay.Format(lines, isImageAddress, sourceComments, (line, number) =>
        {
            if (!numbers.TryGetValue(line, out var values)) numbers[line] = values = [];
            values.Add(number);
        });
        comments.Clear();
        LinkedLine = -1;
        Options.IndentationSize = indentationSize ?? DetectIndentSize(code);
        if (parameterColorizer != null) TextArea.TextView.LineTransformers.Remove(parameterColorizer);
        Text = string.Join('\n', code);
        parameterColorizer = CppParameterColorizer.Create(Document, brackets, CppSyntax.Value);
        if (parameterColorizer != null) TextArea.TextView.LineTransformers.Add(parameterColorizer);
        return sourceComments;
    }

    internal CppNumber? NumberAt(int line, int column) => numbers.TryGetValue(line, out var values)
        ? values.FirstOrDefault(value => column >= value.Start && column < value.Start + value.Length) : null;

    internal int NumberOrdinal(int line, CppNumber number) => numbers[line].IndexOf(number);

    internal void RestoreRadices(IReadOnlyDictionary<(int Line, int Ordinal), CodeNumberRadix> saved)
    {
        foreach (var ((line, ordinal), radix) in saved)
            if (numbers.TryGetValue(line, out var values) && (uint)ordinal < (uint)values.Count)
                ChangeRadix(line, values[ordinal], radix);
    }

    internal void ChangeRadix(int line, CppNumber value, CodeNumberRadix radix)
    {
        if (!numbers.TryGetValue(line, out var values) || !values.Contains(value)) return;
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
        foreach (var number in numbers[line])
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
        RevealCodeLine(line);
    }

    internal void RevealCodeLine(int line)
    {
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
        return CppSemanticColorizer.WithCatalogTypes(HighlightingLoader.Load(reader, HighlightingManager.Instance));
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
            if (editor.LinkedLine < 0 || editor.LinkedLine == editor.CaretLine || !editor.TextArea.Selection.IsEmpty || !textView.VisualLinesValid) return;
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
