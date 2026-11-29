using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace FFXIVPatchParser.Desktop;

public partial class TexturePreview : UserControl
{
    private const double MaxZoom = 32;
    private BitmapSource? bitmap;
    private string? virtualPath;
    private string? details;
    private string? exportName;
    private bool fit;
    private bool copyingPath;
    private int channelOffset = -1;
    private double zoom = 1;
    private Point origin;
    private Point? dragPosition;

    public TexturePreview() => InitializeComponent();

    public static readonly DependencyProperty UseWorkspaceLayoutProperty = DependencyProperty.Register(
        nameof(UseWorkspaceLayout), typeof(bool), typeof(TexturePreview), new PropertyMetadata(false));

    public bool UseWorkspaceLayout
    {
        get => (bool)GetValue(UseWorkspaceLayoutProperty);
        set => SetValue(UseWorkspaceLayoutProperty, value);
    }

    public bool ShowChannelChoices
    {
        get => ChannelChoices.Visibility == Visibility.Visible;
        set => ChannelChoices.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetImage(BitmapSource? bitmap, string? virtualPath = null, string? details = null, string? exportName = null)
    {
        if (Viewport.IsMouseCaptured) Viewport.ReleaseMouseCapture();
        this.bitmap = bitmap;
        this.virtualPath = virtualPath;
        this.details = details;
        this.exportName = exportName;
        UpdateChannelPreview();
        PreviewImage.Width = bitmap?.PixelWidth ?? 0;
        PreviewImage.Height = bitmap?.PixelHeight ?? 0;
        Actions.IsEnabled = bitmap is not null;
        CopyPathButton.IsEnabled = !copyingPath && !string.IsNullOrWhiteSpace(virtualPath);
        Viewport.Cursor = bitmap is null ? Cursors.Arrow : Cursors.SizeAll;
        SetStatus(null);
        ResetView(fitToWindow: false);
    }

    internal Action? CaptureView()
    {
        if (bitmap == null) return null;
        var view = (fit, zoom, origin, channelOffset, Background: BackgroundChoice.SelectedIndex);
        return () =>
        {
            BackgroundChoice.SelectedIndex = view.Background;
            var choice = ChannelChoices.Children.OfType<RadioButton>().FirstOrDefault(button =>
                button.Tag as string == view.channelOffset.ToString());
            if (choice != null) choice.IsChecked = true;
            (fit, zoom, origin) = (view.fit, view.zoom, view.origin);
            if (fit) ResetView(true);
            else UpdateView(VisualTreeHelper.GetDpi(Viewport));
        };
    }

    private void ChangeChannel(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out var offset)) return;
        channelOffset = offset;
        if (bitmap is not null) UpdateChannelPreview();
    }

    private void UpdateChannelPreview()
    {
        if (bitmap is not { } original || channelOffset < 0)
        {
            PreviewImage.Source = bitmap;
            return;
        }

        var source = original.Format == PixelFormats.Bgra32 ? original : new FormatConvertedBitmap(original, PixelFormats.Bgra32, null, 0);
        var width = source.PixelWidth;
        var height = source.PixelHeight;
        var stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        source.CopyPixels(pixels, stride, 0);
        var channel = new byte[checked(width * height)];
        for (var i = 0; i < channel.Length; i++)
            channel[i] = pixels[i * 4 + channelOffset];

        PreviewImage.Source = BitmapSource.Create(width, height, source.DpiX, source.DpiY,
            PixelFormats.Gray8, null, channel, width);
    }

    private void ToggleZoom(object sender, RoutedEventArgs e) => ResetView(fitToWindow: !fit);

    internal void FitToWindow() => ResetView(fitToWindow: true);

    private double FitZoom(DpiScale dpi)
    {
        if (bitmap is null || Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0) return 1;
        return Math.Min(MaxZoom, Math.Min(Viewport.ActualWidth * dpi.DpiScaleX / bitmap.PixelWidth,
            Viewport.ActualHeight * dpi.DpiScaleY / bitmap.PixelHeight));
    }

    private void ResetView(bool fitToWindow)
    {
        fit = fitToWindow;
        var dpi = VisualTreeHelper.GetDpi(Viewport);
        zoom = fit ? FitZoom(dpi) : 1;
        origin = new Point(
            (Viewport.ActualWidth - PreviewImage.Width * zoom / dpi.DpiScaleX) / 2,
            (Viewport.ActualHeight - PreviewImage.Height * zoom / dpi.DpiScaleY) / 2);
        UpdateView(dpi);
    }

    private void ResizeViewport(object sender, SizeChangedEventArgs e)
    {
        Viewport.Clip = UseWorkspaceLayout ? null : new RectangleGeometry(new Rect(e.NewSize), 5, 5);
        if (bitmap is null) return;
        if (fit)
        {
            ResetView(fitToWindow: true);
            return;
        }
        origin.Offset((e.NewSize.Width - e.PreviousSize.Width) / 2,
            (e.NewSize.Height - e.PreviousSize.Height) / 2);
        UpdateView(VisualTreeHelper.GetDpi(Viewport));
    }

    private void ZoomWithWheel(object sender, MouseWheelEventArgs e)
    {
        if (bitmap is null || e.Delta == 0) return;
        var dpi = VisualTreeHelper.GetDpi(Viewport);
        var minZoom = Math.Min(0.05, FitZoom(dpi) / 2);
        var nextZoom = Math.Clamp(zoom * Math.Pow(1.25, e.Delta / 120.0), minZoom, MaxZoom);
        var pointer = e.GetPosition(Viewport);
        origin = pointer + (origin - pointer) * (nextZoom / zoom);
        fit = false;
        zoom = nextZoom;
        UpdateView(dpi);
        e.Handled = true;
    }

    private void StartPan(object sender, MouseButtonEventArgs e)
    {
        if (bitmap is null || !Viewport.CaptureMouse()) return;
        dragPosition = e.GetPosition(Viewport);
        e.Handled = true;
    }

    private void PanImage(object sender, MouseEventArgs e)
    {
        if (dragPosition is not { } previous || e.LeftButton != MouseButtonState.Pressed) return;
        var current = e.GetPosition(Viewport);
        if (current == previous) return;
        dragPosition = current;
        fit = false;
        origin += current - previous;
        UpdateView(VisualTreeHelper.GetDpi(Viewport));
    }

    private void EndPan(object sender, MouseButtonEventArgs e)
    {
        if (!Viewport.IsMouseCaptured) return;
        Viewport.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void StopPan(object sender, MouseEventArgs e) => dragPosition = null;

    private void UpdateView(DpiScale dpi)
    {
        ToggleZoomButton.Content = fit ? "100%" : "适应窗口";
        ToggleZoomButton.ToolTip = fit ? "以原始像素大小居中显示" : "适应窗口并居中";
        if (bitmap is null)
        {
            ImageInfo.Text = "选择一张图片以预览";
            return;
        }

        var scaleX = zoom / dpi.DpiScaleX;
        var scaleY = zoom / dpi.DpiScaleY;
        var width = bitmap.PixelWidth * scaleX;
        var height = bitmap.PixelHeight * scaleY;
        var visibleWidth = Math.Min(20, Math.Min(width, Viewport.ActualWidth));
        var visibleHeight = Math.Min(20, Math.Min(height, Viewport.ActualHeight));
        origin.X = Math.Clamp(origin.X, visibleWidth - width, Viewport.ActualWidth - visibleWidth);
        origin.Y = Math.Clamp(origin.Y, visibleHeight - height, Viewport.ActualHeight - visibleHeight);
        var offsetX = Math.Round(origin.X * dpi.DpiScaleX) / dpi.DpiScaleX;
        var offsetY = Math.Round(origin.Y * dpi.DpiScaleY) / dpi.DpiScaleY;
        ImageTransform.Matrix = new Matrix(scaleX, 0, 0, scaleY, offsetX, offsetY);
        RenderOptions.SetBitmapScalingMode(PreviewImage,
            zoom >= 1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);

        var dimensions = $"{bitmap.PixelWidth:N0} × {bitmap.PixelHeight:N0} 像素 · {zoom * 100:0.##}%";
        ImageInfo.Text = "";
        ToggleZoomButton.ToolTip = $"{ToggleZoomButton.ToolTip}{Environment.NewLine}{dimensions}" +
            (string.IsNullOrWhiteSpace(details) ? "" : $" · {details}");
    }

    private void ChangeBackground(object sender, SelectionChangedEventArgs e)
    {
        if (Viewport is null) return;
        Viewport.Background = BackgroundChoice.SelectedIndex switch
        {
            1 => new SolidColorBrush(Color.FromRgb(28, 35, 47)),
            2 => Brushes.White,
            _ => (Brush)FindResource("Checkerboard")
        };
    }

    private async void CopyPath(object sender, RoutedEventArgs e)
    {
        if (copyingPath || string.IsNullOrWhiteSpace(virtualPath) || PresentationSource.FromVisual(this) is not HwndSource source) return;
        var path = virtualPath;
        copyingPath = true;
        CopyPathButton.IsEnabled = false;
        try
        {
            var copied = await ClipboardText.TryCopyAsync(source.Handle, path);
            if (path == virtualPath)
                MainWindow.Notify(this, copied ? "已复制资源路径" : "剪贴板正被占用，请稍后重试。");
        }
        catch (Win32Exception ex)
        {
            if (path == virtualPath) MainWindow.Notify(this, "无法复制资源路径 · " + ex.Message);
        }
        finally
        {
            copyingPath = false;
            CopyPathButton.IsEnabled = !string.IsNullOrWhiteSpace(virtualPath);
        }
    }

    private async void SavePng(object sender, RoutedEventArgs e) => await SavePngAsync();

    internal async Task SavePngAsync()
    {
        if (bitmap is not { } image) return;
        SavePngButton.IsEnabled = false;
        SetStatus(null);
        try
        {
            var saved = await ExportPngAsync(image, exportName ?? virtualPath ?? "texture", Window.GetWindow(this));
            if (saved is not null && ReferenceEquals(image, bitmap))
                SetStatus($"已保存 {Path.GetFileName(saved)}", saved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or NotSupportedException or ExternalException)
        {
            if (ReferenceEquals(image, bitmap)) SetStatus("无法保存 PNG", ex.Message, error: true);
        }
        finally
        {
            SavePngButton.IsEnabled = true;
        }
    }

    internal static async Task<string?> ExportPngAsync(BitmapSource image, string suggestedPath, Window? owner)
    {
        var exportDirectory = Path.Combine(Workspace.Temp, "exports");
        var dialog = new SaveFileDialog
        {
            Title = "导出为 PNG",
            Filter = "PNG 图片 (*.png)|*.png",
            DefaultExt = ".png",
            AddExtension = true,
            FileName = SuggestedFileName(suggestedPath),
            InitialDirectory = exportDirectory
        };
        try
        {
            Directory.CreateDirectory(exportDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            dialog.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        }

        if ((owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) != true) return null;

        var pngSource = !image.IsFrozen && image.CanFreeze ? (BitmapSource)image.GetAsFrozen() : image;
        var path = dialog.FileName;
        if (pngSource.IsFrozen)
            await Task.Run(() => WritePng(pngSource, path));
        else
            WritePng(pngSource, path);

        return path;
    }

    private static string SuggestedFileName(string path)
    {
        var separator = path.LastIndexOfAny(['/', '\\', '#']);
        var fileName = Path.GetFileNameWithoutExtension(path[(separator + 1)..]);
        var invalid = Path.GetInvalidFileNameChars();
        fileName = string.Concat(fileName.Select(character => invalid.Contains(character) ? '_' : character)).Trim();
        return (string.IsNullOrEmpty(fileName) ? "texture" : fileName) + ".png";
    }

    private static void WritePng(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName() + ".partial");
        var file = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (file) encoder.Save(file);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private void SetStatus(string? text, string? description = null, bool error = false)
    {
        ActionStatus.Text = text ?? "";
        ActionStatus.ToolTip = description;
        ActionStatus.Foreground = error ? Brushes.Firebrick : (Brush)FindResource("Muted");
        ActionStatus.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
