using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

public sealed class AssemblySyntaxText : TextBlock
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments), typeof(IReadOnlyList<ClientInstructionToken>), typeof(AssemblySyntaxText),
        new PropertyMetadata(null, OnContentChanged));

    public static readonly DependencyProperty CommentProperty = DependencyProperty.Register(
        nameof(Comment), typeof(string), typeof(AssemblySyntaxText), new PropertyMetadata(null, OnContentChanged));
    public static readonly DependencyProperty CommentPrefixProperty = DependencyProperty.Register(
        nameof(CommentPrefix), typeof(string), typeof(AssemblySyntaxText), new PropertyMetadata("  ; ", OnContentChanged));

    private static readonly Brush MnemonicBrush = CreateBrush(34, 77, 152);
    private static readonly Brush RegisterBrush = CreateBrush(107, 61, 150);
    private static readonly Brush NumberBrush = CreateBrush(142, 71, 24);
    private static readonly Brush AddressBrush = CreateBrush(67, 87, 109);
    private static readonly Brush FunctionBrush = CreateBrush(22, 92, 143);
    private static readonly Brush VirtualTableBrush = CreateBrush(132, 46, 104);
    private static readonly Brush InstanceBrush = CreateBrush(0, 105, 108);
    private static readonly Brush StaticBrush = CreateBrush(121, 85, 13);
    private static readonly Brush KeywordBrush = CreateBrush(80, 103, 123);
    private static readonly Brush TypeBrush = CreateBrush(38, 127, 153);
    private static readonly Brush FieldBrush = CreateBrush(0, 16, 128);
    private static readonly Brush StringBrush = CreateBrush(163, 21, 21);
    private static readonly Brush CommentBrush = CreateBrush(0, 115, 0);
    private Run? commentRun;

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
        target.UpdateComment();
    }

    private void UpdateSegments()
    {
        // 虚拟表格回收单元格时，可原地更新上一行的 Run。
        var inlines = Inlines;
        Inline? previous = inlines.FirstInline;
        if (Segments is { } segments)
            foreach (var segment in segments)
            {
                if (previous is Run run && !ReferenceEquals(run, commentRun))
                {
                    previous = run.NextInline;
                    SetSegment(run, segment);
                }
                else
                {
                    var added = new Run();
                    SetSegment(added, segment);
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
        foreach (var segment in segments)
        {
            var run = new Run();
            SetSegment(run, segment);
            inlines.Add(run);
        }
        if (!string.IsNullOrEmpty(comment))
            inlines.Add(new Run(CommentSuffix(comment, commentPrefix)) { Foreground = CommentBrush });
    }

    private static void SetSegment(Run run, ClientInstructionToken segment)
    {
        if (run.Text != segment.Text) run.Text = segment.Text;
        if (run.Tag is ClientInstructionTokenKind previous && previous == segment.Kind) return;
        run.Tag = segment.Kind;
        var color = segment.Kind switch
        {
            ClientInstructionTokenKind.Mnemonic => MnemonicBrush,
            ClientInstructionTokenKind.Register or ClientInstructionTokenKind.OperandEncoding => RegisterBrush,
            ClientInstructionTokenKind.Number => NumberBrush,
            ClientInstructionTokenKind.Address => AddressBrush,
            ClientInstructionTokenKind.FunctionSymbol => FunctionBrush,
            ClientInstructionTokenKind.VirtualTableSymbol => VirtualTableBrush,
            ClientInstructionTokenKind.InstanceSymbol => InstanceBrush,
            ClientInstructionTokenKind.StaticSymbol => StaticBrush,
            ClientInstructionTokenKind.Keyword => KeywordBrush,
            ClientInstructionTokenKind.Type => TypeBrush,
            ClientInstructionTokenKind.Field => FieldBrush,
            ClientInstructionTokenKind.String => StringBrush,
            _ => null
        };
        if (color != null) run.Foreground = color;
        else run.ClearValue(TextElement.ForegroundProperty);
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
