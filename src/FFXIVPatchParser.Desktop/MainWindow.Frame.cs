using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace FFXIVPatchParser.Desktop;

public partial class MainWindow
{
    private bool usesSystemWindowFrame;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ||
            DwmIsCompositionEnabled(out var compositionEnabled) < 0 || !compositionEnabled) return;

        var handle = new WindowInteropHelper(this).Handle;
        var preference = 2; // DWMWCP_ROUND，由系统随最大化、贴靠状态调整圆角。
        if (DwmSetWindowAttribute(handle, 33, ref preference, sizeof(int)) < 0) return;

        usesSystemWindowFrame = true;
        var chrome = WindowChrome.GetWindowChrome(this);
        chrome.UseAeroCaptionButtons = false;
        chrome.CornerRadius = default;
        // 非零玻璃边距让 WindowChrome 清除 HRGN，交由 DWM 合成抗锯齿圆角和阴影。
        // https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Shell/WindowChromeWorker.cs
        chrome.GlassFrameThickness = new Thickness(1);

        var outline = (SolidColorBrush)FindResource("ShellWindowOutline");
        var background = (SolidColorBrush)FindResource("ShellBase");
        var borderColor = CompositeBorderColor(outline.Color, background.Color);
        // DWMWA_BORDER_COLOR 仅控制颜色；失败时保留系统默认描边。
        _ = DwmSetWindowAttribute(handle, 34, ref borderColor, sizeof(int));
        UpdateWindowFillClip();
    }

    private static int CompositeBorderColor(Color foreground, Color background)
    {
        var alpha = foreground.A / 255d;
        var red = (int)Math.Round(foreground.R * alpha + background.R * (1 - alpha));
        var green = (int)Math.Round(foreground.G * alpha + background.G * (1 - alpha));
        var blue = (int)Math.Round(foreground.B * alpha + background.B * (1 - alpha));
        return red | green << 8 | blue << 16;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint handle, int attribute, ref int value, int size);
}
