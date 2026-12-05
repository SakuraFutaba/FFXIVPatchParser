using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private (FontFamily Family, FontStyle Style, FontWeight Weight, FontStretch Stretch, double Size, DpiScale Dpi)? machineCodeFont;
    private double? initialMachineCodeWidth;

    private void AssemblyMachineCodeLayoutUpdated(object? sender, EventArgs e)
    {
        if (AssemblyMachineCodeMeasure is not { } sample || AssemblyMachineCodeColumn is not { } column) return;
        var dpi = VisualTreeHelper.GetDpi(sample);
        var metrics = (sample.FontFamily, sample.FontStyle, sample.FontWeight, sample.FontStretch, sample.FontSize, dpi);
        if (machineCodeFont is { } previousMetrics && previousMetrics.Equals(metrics)) return;
        machineCodeFont = metrics;
        var typeface = new Typeface(sample.FontFamily, sample.FontStyle, sample.FontWeight, sample.FontStretch);

        double Measure(string value) => new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, sample.FontSize, Brushes.Black, dpi.PixelsPerDip).WidthIncludingTrailingWhitespace;

        // x86-64 单条指令最多 15 字节。每个字节显示两位十六进制，字节之间留一个空格。
        const int maxInstructionBytes = 15;
        const double cellPadding = 10; // WorkspaceTableCell 两侧各 5 DIP。
        double digitWidth = "0123456789ABCDEF".Max(digit => Measure(digit.ToString()));
        double fullWidth = maxInstructionBytes * 2 * digitWidth +
            (maxInstructionBytes - 1) * Measure(" ") + cellPadding + 2;
        double width = Math.Ceiling(fullWidth / 2 * dpi.DpiScaleX) / dpi.DpiScaleX;

        if (initialMachineCodeWidth is { } previous && (!column.Width.IsAbsolute || Math.Abs(column.Width.Value - previous) > 0.01))
            return;
        column.Width = new DataGridLength(width);
        initialMachineCodeWidth = width;
    }
}
