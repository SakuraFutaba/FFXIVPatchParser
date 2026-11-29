using System.Buffers;
using System.Globalization;
using System.Windows.Data;

namespace FFXIVPatchParser.Desktop;

internal static class TableCellPresentation
{
    public const double HorizontalPadding = 5;

    private static readonly SearchValues<char> lineBreaks = SearchValues.Create("\r\n\u0085\u2028\u2029");
    private static readonly IValueConverter firstLine = new FirstLineConverter();

    public static string ShowText(string text, bool showAllLines)
    {
        if (showAllLines) return text;
        var lineEnd = text.AsSpan().IndexOfAny(lineBreaks);
        return lineEnd < 0 ? text : text[..lineEnd];
    }

    public static Binding TextBinding(string path, bool showAllLines) => new(path)
    {
        Converter = showAllLines ? null : firstLine
    };

    private sealed class FirstLineConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is string text ? ShowText(text, showAllLines: false) : value;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
