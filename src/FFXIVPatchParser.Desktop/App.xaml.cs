using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

public partial class App : Application
{
    static App()
    {
        EventManager.RegisterClassHandler(typeof(FrameworkElement), Keyboard.PreviewGotKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler(ReplaceThemeFocusVisual), handledEventsToo: true);
    }

    private static void ReplaceThemeFocusVisual(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not FrameworkElement element || !ReferenceEquals(element, e.NewFocus)) return;
        var property = FrameworkElement.FocusVisualStyleProperty;
        // 原生主题可能直接指定虚线模板，应用级的默认焦点样式无法覆盖它。
        if (DependencyPropertyHelper.GetValueSource(element, property).BaseValueSource is BaseValueSource.DefaultStyle or BaseValueSource.DefaultStyleTrigger)
            element.SetCurrentValue(property, Current?.TryFindResource(SystemParameters.FocusVisualStyleKey));
    }

    public static readonly DependencyProperty ShowSearchClearButtonProperty =
        DependencyProperty.RegisterAttached("ShowSearchClearButton", typeof(bool), typeof(App), new PropertyMetadata(false));

    public static bool GetShowSearchClearButton(DependencyObject target) => (bool)target.GetValue(ShowSearchClearButtonProperty);

    public static void SetShowSearchClearButton(DependencyObject target, bool value) =>
        target.SetValue(ShowSearchClearButtonProperty, value);

    public static readonly DependencyProperty ClipBottomCornerRadiusProperty =
        DependencyProperty.RegisterAttached("ClipBottomCornerRadius", typeof(double), typeof(App),
            new PropertyMetadata(0d, ClipCornerRadiusChanged));

    public static readonly DependencyProperty ClipCornerRadiusProperty =
        DependencyProperty.RegisterAttached("ClipCornerRadius", typeof(CornerRadius), typeof(App),
            new PropertyMetadata(default(CornerRadius), ClipCornerRadiusChanged));

    public static CornerRadius GetClipCornerRadius(DependencyObject target) => (CornerRadius)target.GetValue(ClipCornerRadiusProperty);

    public static void SetClipCornerRadius(DependencyObject target, CornerRadius value) =>
        target.SetValue(ClipCornerRadiusProperty, value);

    public static double GetClipBottomCornerRadius(DependencyObject target) => (double)target.GetValue(ClipBottomCornerRadiusProperty);

    public static void SetClipBottomCornerRadius(DependencyObject target, double value) =>
        target.SetValue(ClipBottomCornerRadiusProperty, value);

    private static void ClipCornerRadiusChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not FrameworkElement element) return;
        element.SizeChanged -= UpdateCornerClip;
        if (GetClipBottomCornerRadius(element) > 0 || GetClipCornerRadius(element) != default(CornerRadius))
        {
            element.SizeChanged += UpdateCornerClip;
            SetCornerClip(element, element.RenderSize);
        }
        else element.ClearValue(UIElement.ClipProperty);
    }

    private static void UpdateCornerClip(object sender, SizeChangedEventArgs e) =>
        SetCornerClip((FrameworkElement)sender, e.NewSize);

    private static void SetCornerClip(FrameworkElement element, Size size)
    {
        var (width, height) = (size.Width, size.Height);
        var corners = GetClipCornerRadius(element);
        if (corners == default(CornerRadius)) corners = new CornerRadius(0, 0, GetClipBottomCornerRadius(element), GetClipBottomCornerRadius(element));
        var limit = Math.Max(0, Math.Min(width, height) / 2);
        var topLeft = Math.Clamp(corners.TopLeft, 0, limit);
        var topRight = Math.Clamp(corners.TopRight, 0, limit);
        var bottomRight = Math.Clamp(corners.BottomRight, 0, limit);
        var bottomLeft = Math.Clamp(corners.BottomLeft, 0, limit);
        var clip = new StreamGeometry();
        using (var path = clip.Open())
        {
            path.BeginFigure(new Point(topLeft, 0), isFilled: true, isClosed: true);
            path.LineTo(new Point(width - topRight, 0), false, false);
            path.ArcTo(new Point(width, topRight), new Size(topRight, topRight), 0, false, SweepDirection.Clockwise, false, false);
            path.LineTo(new Point(width, height - bottomRight), false, false);
            path.ArcTo(new Point(width - bottomRight, height), new Size(bottomRight, bottomRight), 0, false, SweepDirection.Clockwise, false, false);
            path.LineTo(new Point(bottomLeft, height), false, false);
            path.ArcTo(new Point(0, height - bottomLeft), new Size(bottomLeft, bottomLeft), 0, false, SweepDirection.Clockwise, false, false);
            path.LineTo(new Point(0, topLeft), false, false);
            path.ArcTo(new Point(topLeft, 0), new Size(topLeft, topLeft), 0, false, SweepDirection.Clockwise, false, false);
        }
        clip.Freeze();
        element.Clip = clip;
    }

    private void ClearSearchText(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { TemplatedParent: TextBox search }) return;
        search.Focus();
        search.Clear();
        e.Handled = true;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        var temporary = Path.Combine(Workspace.Temp, "temp");
        Directory.CreateDirectory(temporary);
        Environment.SetEnvironmentVariable("TEMP", temporary);
        Environment.SetEnvironmentVariable("TMP", temporary);
        base.OnStartup(e);
    }
}
