using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public sealed record AssemblyRowReference(string Kind, uint Id, string? Label, int? OperandIndex = null);

public sealed class AssemblySyntaxText : TextBlock
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments), typeof(IReadOnlyList<ClientInstructionToken>), typeof(AssemblySyntaxText),
        new PropertyMetadata(null, OnContentChanged));

    public static readonly DependencyProperty CommentProperty = DependencyProperty.Register(
        nameof(Comment), typeof(string), typeof(AssemblySyntaxText), new PropertyMetadata(null, OnContentChanged));
    public static readonly DependencyProperty CommentPrefixProperty = DependencyProperty.Register(
        nameof(CommentPrefix), typeof(string), typeof(AssemblySyntaxText), new PropertyMetadata("  ; ", OnContentChanged));
    public static readonly DependencyProperty RowReferenceProperty = DependencyProperty.Register(
        nameof(RowReference), typeof(IReadOnlyList<AssemblyRowReference>), typeof(AssemblySyntaxText), new PropertyMetadata(null, OnContentChanged));

    public static readonly RoutedEvent ReferenceRequestedEvent = EventManager.RegisterRoutedEvent(
        "ReferenceRequested", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(AssemblySyntaxText));
    public static readonly RoutedEvent JumpRequestedEvent = EventManager.RegisterRoutedEvent(
        "JumpRequested", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(AssemblySyntaxText));
    private static readonly Brush MnemonicBrush = CreateBrush(34, 77, 152);
    private static readonly Brush ControlFlowBrush = CreateBrush(175, 0, 219);
    private static readonly Brush RegisterBrush = CreateBrush(107, 61, 150);
    private static readonly Brush NumberBrush = CreateBrush(9, 126, 82);
    private static readonly Brush AddressBrush = CreateBrush(156, 87, 0);
    private static readonly Brush FunctionBrush = CreateBrush(130, 80, 223);
    private static readonly Brush VirtualTableBrush = CreateBrush(132, 46, 104);
    private static readonly Brush InstanceBrush = CreateBrush(0, 105, 108);
    private static readonly Brush StaticBrush = CreateBrush(8, 112, 90);
    private static readonly Brush KeywordBrush = CreateBrush(80, 103, 123);
    private static readonly Brush TypeBrush = CreateBrush(38, 127, 153);
    private static readonly Brush FieldBrush = CreateBrush(0, 16, 128);
    private static readonly Brush StringBrush = CreateBrush(163, 21, 21);
    private static readonly Brush CommentBrush = CreateBrush(102, 111, 121);
    private static readonly Brush LinkHoverBrush = CreateBrush(0, 105, 204);
    private static readonly Style LocationLinkStyle = CreateLocationLinkStyle();
    private Run? commentRun;
    private Run? pressedLocationLink;

    public AssemblySyntaxText()
    {
        Loaded += (_, _) =>
        {
            EditorVisualPreferences.Changed += RefreshBracketColors;
            RefreshBracketColors();
        };
        Unloaded += (_, _) => EditorVisualPreferences.Changed -= RefreshBracketColors;
    }

    private void RefreshBracketColors()
    {
        int depth = 0;
        foreach (var run in Inlines.OfType<Run>())
        {
            if (run.Tag is not ClientInstructionTokenKind.Punctuation || ReferenceEquals(run.Foreground, CommentBrush)) continue;
            int level = -1;
            foreach (char c in run.Text)
            {
                if (c is '(' or '[') level = depth++;
                if (c is ')' or ']') level = depth = Math.Max(0, depth - 1);
            }
            if (level >= 0)
                run.Foreground = CodeEditorPalette.Rainbow[level % CodeEditorPalette.Rainbow.Length];
            else run.ClearValue(TextElement.ForegroundProperty);
        }
    }

    internal IEnumerable<int> MatchingBrackets(int caret)
    {
        if (Segments == null) yield break;
        var stack = new Stack<(char Kind, int Offset)>();
        var pairs = new List<(int Left, int Right)>();
        int offset = 0;
        foreach (var segment in Segments)
        {
            if (segment.Kind == ClientInstructionTokenKind.Punctuation)
                for (int i = 0; i < segment.Text.Length; i++)
                {
                    char c = segment.Text[i];
                    if (c is '(' or '[') stack.Push((c, offset + i));
                    else if (c is ')' or ']' && stack.TryPeek(out var open) &&
                        open.Kind == (c == ')' ? '(' : '['))
                        pairs.Add((stack.Pop().Offset, offset + i));
                }
            offset += segment.Text.Length;
        }
        foreach (int position in new[] { caret, caret - 1 })
            foreach (var pair in pairs)
                if (position == pair.Left || position == pair.Right)
                {
                    yield return pair.Left;
                    yield return pair.Right;
                    yield break;
                }
        foreach (var pair in pairs)
            if (pair.Left < caret && caret < pair.Right)
            {
                yield return pair.Left;
                yield return pair.Right;
                yield break;
            }
    }

    private static Style CreateLocationLinkStyle()
    {
        var style = new Style(typeof(Run));
        style.Setters.Add(new Setter(FrameworkContentElement.CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(TextElement.ForegroundProperty, MnemonicBrush));
        var hover = new Trigger { Property = ContentElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(TextElement.ForegroundProperty, LinkHoverBrush));
        style.Triggers.Add(hover);
        style.Seal();
        return style;
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            pressedLocationLink = IsLocationLink(e.OriginalSource) ? (Run)e.OriginalSource : null;
            if (pressedLocationLink != null)
            {
                e.Handled = true;
                return;
            }
        }
        base.OnPreviewMouseDown(e);
    }

    protected override void OnPreviewMouseUp(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && pressedLocationLink is { } link)
        {
            pressedLocationLink = null;
            if (ReferenceEquals(e.OriginalSource, link))
            {
                e.Handled = true;
                var requested = link.Tag is ClientInstructionTokenKind.JumpCount ? JumpRequestedEvent : ReferenceRequestedEvent;
                var segments = Segments;
                // 等松开事件处理完再打开 Popup，避免同一次点击触发它的外部关闭。
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    if (IsVisible && ReferenceEquals(segments, Segments) && ReferenceEquals(link.Parent, this))
                        RaiseEvent(new RoutedEventArgs(requested, this));
                });
                return;
            }
        }
        base.OnPreviewMouseUp(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        pressedLocationLink = null;
        base.OnMouseLeave(e);
    }

    internal static bool IsLocationLink(object? source) => source is Run run && IsLocationLinkKind(run.Tag);

    private static bool IsLocationLinkKind(object? kind) =>
        kind is ClientInstructionTokenKind.ReferenceCount or ClientInstructionTokenKind.JumpCount;

    public IReadOnlyList<ClientInstructionToken>? Segments
    {
        get => (IReadOnlyList<ClientInstructionToken>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    public string? Comment
    {
        get => (string?)GetValue(CommentProperty);
        set => SetValue(CommentProperty, value);
    }

    public IReadOnlyList<AssemblyRowReference>? RowReference
    {
        get => (IReadOnlyList<AssemblyRowReference>?)GetValue(RowReferenceProperty);
        set => SetValue(RowReferenceProperty, value);
    }

    public string CommentPrefix
    {
        get => (string)GetValue(CommentPrefixProperty);
        set => SetValue(CommentPrefixProperty, value);
    }

    internal static string CommentSuffix(string? comment, string prefix = "  ; ")
    {
        if (string.IsNullOrEmpty(comment)) return "";
        int end = comment.AsSpan().IndexOfAny('\r', '\n');
        return prefix + (end < 0 ? comment : comment[..end] + "…");
    }

    private static void OnContentChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var target = (AssemblySyntaxText)sender;
        if (e.Property == SegmentsProperty) target.UpdateSegments();
        if (e.Property == RowReferenceProperty || e.Property == SegmentsProperty && target.RowReference != null)
            target.UpdateReferenceToolTip();
        target.UpdateComment();
        if (e.Property == SegmentsProperty) target.RefreshBracketColors();
    }

    private void UpdateReferenceToolTip()
    {
        var inline = Inlines.FirstInline;
        if (Segments == null) return;
        for (int i = 0; i < Segments.Count; i++)
        {
            if (inline is not Run run) break;
            inline = run.NextInline;
            var matches = RowReference is { } references
                ? references.Where(reference => MatchesGameReference(Segments, i, reference.OperandIndex, reference.Id))
                    .DistinctBy(reference => (reference.Kind, reference.Id)).ToArray()
                : [];
            run.ToolTip = matches.Length == 0 ? null : ReferenceLabelCards(matches);
        }
    }

    internal static bool MatchesGameReference(IReadOnlyList<ClientInstructionToken> tokens, int index, int? operandIndex, uint id)
    {
        var token = tokens[index];
        if (token.Kind != ClientInstructionTokenKind.Number || token.RawNumber == null || token.OperandIndex == null) return false;
        if (index > 0 && tokens[index - 1].Text == "*" || index + 1 < tokens.Count && tokens[index + 1].Text == "*")
            return false;
        return operandIndex is int operand ? token.OperandIndex == operand : token.RawNumber == id;
    }

    internal static FrameworkElement ReferenceLabelCards(IReadOnlyList<AssemblyRowReference> references)
    {
        if (references.Count == 1)
        {
            var reference = references[0];
            return ExeFunctionResearchView.ReferenceLabelCard(reference.Kind, reference.Id, reference.Label);
        }
        var group = new StackPanel();
        foreach (var reference in references)
        {
            var card = ExeFunctionResearchView.ReferenceLabelCard(reference.Kind, reference.Id, reference.Label);
            if (group.Children.Count > 0) card.Margin = new Thickness(0, 8, 0, 0);
            group.Children.Add(card);
        }
        return group;
    }

    private void UpdateSegments()
    {
        pressedLocationLink = null;
        // 虚拟表格回收单元格时，可原地更新上一行的 Run。
        var inlines = Inlines;
        Inline? previous = inlines.FirstInline;
        bool isMemoryValue = false;
        if (Segments is { } segments)
            foreach (var segment in segments)
            {
                isMemoryValue |= segment.Kind == ClientInstructionTokenKind.MemoryValueLabel;
                if (previous is Run run && !ReferenceEquals(run, commentRun))
                {
                    previous = run.NextInline;
                    SetSegment(run, segment, isMemoryValue);
                }
                else
                {
                    var added = new Run();
                    SetSegment(added, segment, isMemoryValue);
                    if (commentRun == null) inlines.Add(added);
                    else inlines.InsertBefore(commentRun, added);
                }
            }
        while (previous != null && !ReferenceEquals(previous, commentRun))
        {
            Inline? next = previous.NextInline;
            inlines.Remove(previous);
            previous = next;
        }
    }

    private void UpdateComment()
    {
        string suffix = Segments == null ? "" : CommentSuffix(Comment, CommentPrefix);
        if (suffix.Length == 0)
        {
            if (commentRun != null) Inlines.Remove(commentRun);
            commentRun = null;
        }
        else if (commentRun == null)
        {
            commentRun = new Run(suffix) { Foreground = CommentBrush };
            Inlines.Add(commentRun);
        }
        else if (commentRun.Text != suffix) commentRun.Text = suffix;
    }

    internal static void AppendContent(InlineCollection inlines, IReadOnlyList<ClientInstructionToken> segments,
        string? comment = null, string commentPrefix = "  ; ")
    {
        bool isMemoryValue = false;
        foreach (var segment in segments)
        {
            isMemoryValue |= segment.Kind == ClientInstructionTokenKind.MemoryValueLabel;
            var run = new Run();
            SetSegment(run, segment, isMemoryValue);
            inlines.Add(run);
        }
        if (!string.IsNullOrEmpty(comment))
            inlines.Add(new Run(CommentSuffix(comment, commentPrefix)) { Foreground = CommentBrush });
    }

    private static void SetSegment(Run run, ClientInstructionToken segment, bool isMemoryValue)
    {
        bool isLocationLink = IsLocationLinkKind(segment.Kind);
        isMemoryValue &= !isLocationLink;
        bool textChanged = run.Text != segment.Text;
        if (textChanged) run.Text = segment.Text;
        if (run.Tag is ClientInstructionTokenKind previous && previous == segment.Kind &&
            !(textChanged && segment.Kind == ClientInstructionTokenKind.Mnemonic) &&
            isMemoryValue == ReferenceEquals(run.ReadLocalValue(TextElement.ForegroundProperty), CommentBrush)) return;
        run.Tag = segment.Kind;
        if (isLocationLink) run.Style = LocationLinkStyle;
        else if (ReferenceEquals(run.Style, LocationLinkStyle)) run.ClearValue(FrameworkContentElement.StyleProperty);
        var color = isMemoryValue ? CommentBrush : segment.Kind switch
        {
            ClientInstructionTokenKind.Mnemonic when IsControlFlow(segment.Text) => ControlFlowBrush,
            ClientInstructionTokenKind.Mnemonic => MnemonicBrush,
            ClientInstructionTokenKind.Register or ClientInstructionTokenKind.OperandEncoding => RegisterBrush,
            ClientInstructionTokenKind.Number => NumberBrush,
            ClientInstructionTokenKind.Address => AddressBrush,
            ClientInstructionTokenKind.FunctionSymbol => FunctionBrush,
            ClientInstructionTokenKind.VirtualTableSymbol => VirtualTableBrush,
            ClientInstructionTokenKind.InstanceSymbol => InstanceBrush,
            ClientInstructionTokenKind.StaticSymbol => StaticBrush,
            ClientInstructionTokenKind.Keyword or ClientInstructionTokenKind.OperandQualifier => KeywordBrush,
            ClientInstructionTokenKind.Type => TypeBrush,
            ClientInstructionTokenKind.Field => FieldBrush,
            ClientInstructionTokenKind.String => StringBrush,
            _ => null
        };
        if (color != null) run.Foreground = color;
        else run.ClearValue(TextElement.ForegroundProperty);
    }

    private static bool IsControlFlow(string mnemonic)
    {
        string word = mnemonic.Trim().ToLowerInvariant();
        return word.StartsWith('j') || word.StartsWith("loop", StringComparison.Ordinal) ||
            word is "call" or "ret" or "retf" or "iret" or "iretd" or "iretq" or "int" or "int1" or "int3" or
                "into" or "syscall" or "sysret" or "sysenter" or "sysexit" or "xbegin";
    }

    private static Brush CreateBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}

public sealed class AssemblySyntaxColumn : DataGridBoundColumn
{
    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem) => new AssemblySyntaxText { Style = ElementStyle };

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) => GenerateElement(cell, dataItem);
}
