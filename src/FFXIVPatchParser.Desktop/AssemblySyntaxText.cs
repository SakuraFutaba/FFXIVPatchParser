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

    private static readonly Brush MnemonicBrush = CreateBrush(34, 77, 152);
    private static readonly Brush RegisterBrush = CreateBrush(107, 61, 150);
    private static readonly Brush NumberBrush = CreateBrush(142, 71, 24);
    private static readonly Brush AddressBrush = CreateBrush(6, 104, 96);
    private static readonly Brush KeywordBrush = CreateBrush(80, 103, 123);
    private static readonly Brush CommentBrush = CreateBrush(0, 115, 0);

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

    internal static string CommentSuffix(string? comment)
    {
        if (string.IsNullOrEmpty(comment)) return "";
        int end = comment.AsSpan().IndexOfAny('\r', '\n');
        return "  ; " + (end < 0 ? comment : comment[..end] + "…");
    }

    private static void OnContentChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var target = (AssemblySyntaxText)sender;
        target.Inlines.Clear();
        if (target.Segments is not { } segments) return;
        foreach (var segment in segments)
        {
            var run = new Run(segment.Text);
            var color = segment.Kind switch
            {
                ClientInstructionTokenKind.Mnemonic => MnemonicBrush,
                ClientInstructionTokenKind.Register or ClientInstructionTokenKind.OperandEncoding => RegisterBrush,
                ClientInstructionTokenKind.Number => NumberBrush,
                ClientInstructionTokenKind.Address => AddressBrush,
                ClientInstructionTokenKind.Keyword => KeywordBrush,
                _ => null
            };
            if (color != null) run.Foreground = color;
            target.Inlines.Add(run);
        }
        if (target.Comment is { Length: > 0 } comment)
            target.Inlines.Add(new Run(CommentSuffix(comment)) { Foreground = CommentBrush });
    }

    private static Brush CreateBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
