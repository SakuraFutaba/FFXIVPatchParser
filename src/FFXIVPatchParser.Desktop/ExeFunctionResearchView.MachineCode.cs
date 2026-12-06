using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    // 国服 7.59 客户端已解码指令长度的第 95 百分位。列宽只随字体和 DPI 换算。
    private const int DefaultMachineCodeBytes = 7;
    private const int CompactImageBytes = 9;
    private const int DataRowBytes = 16;
    private (FontFamily Family, FontStyle Style, FontWeight Weight, FontStretch Stretch, double Size, DpiScale Dpi,
        TextFormattingMode Mode, int Bytes)? machineCodeFont;
    private double? initialMachineCodeWidth;
    private double? initialAddressWidth;

    private void AssemblyMachineCodeLayoutUpdated(object? sender, EventArgs e)
    {
        if (AssemblyMachineCodeMeasure is not { } sample || AssemblyMachineCodeColumn is not { } column ||
            AssemblyRvaColumn is not { } addressColumn) return;
        int bytes = DefaultMachineCodeBytes;
        if (imageRows is { Count: > 0 } rows)
        {
            var row = rows.RowAt(Math.Clamp(imageTopRow, 0, rows.Count - 1));
            var data = row.ImageRow!;
            bytes = data.Bytes.Length == 0 || data.Section == "HEADER" ||
                (data.Rva is uint address && index?.IsExecutableRva(address) == true) ? CompactImageBytes : DataRowBytes;
        }
        var dpi = VisualTreeHelper.GetDpi(AssemblyRows);
        var family = AssemblyRows.TryFindResource("DisassemblyFont") as FontFamily ?? sample.FontFamily;
        double fontSize = AssemblyRows.TryFindResource("DisassemblyTableFontSize") is double size ? size : sample.FontSize;
        var weight = AssemblyRows.TryFindResource("DisassemblyFontWeight") is FontWeight value ? value : sample.FontWeight;
        var mode = TextOptions.GetTextFormattingMode(AssemblyRows);
        var metrics = (family, sample.FontStyle, weight, sample.FontStretch, fontSize, dpi, mode, bytes);
        if (machineCodeFont is { } previousMetrics && previousMetrics.Equals(metrics)) return;
        machineCodeFont = metrics;
        var typeface = new Typeface(family, sample.FontStyle, weight, sample.FontStretch);

        double Measure(string value) => new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, fontSize, Brushes.Black, null, mode, dpi.PixelsPerDip).WidthIncludingTrailingWhitespace;

        const double cellPadding = 10; // WorkspaceTableCell 两侧各 5 DIP。
        double digitWidth = "0123456789ABCDEF".Max(digit => Measure(digit.ToString()));
        double measuredWidth = bytes == CompactImageBytes
            ? Measure("00 00 00 00 00 00 00 00  00 ")
            : bytes * 2 * digitWidth + (bytes == DataRowBytes ? bytes : bytes - 1) * Measure(" ") + cellPadding + 2;
        SetMeasuredWidth(column, measuredWidth, ref initialMachineCodeWidth);
        SetMeasuredWidth(addressColumn, AssemblyBranchGutter.AddressInset + Measure("000000000  "), ref initialAddressWidth);

        void SetMeasuredWidth(DataGridColumn target, double measure, ref double? previous)
        {
            double width = Math.Ceiling(measure * dpi.DpiScaleX) / dpi.DpiScaleX;
            if (previous is double prior && (!target.Width.IsAbsolute || Math.Abs(target.Width.Value - prior) > 0.01 || width == prior)) return;
            target.Width = new DataGridLength(width);
            previous = width;
        }
    }
}
