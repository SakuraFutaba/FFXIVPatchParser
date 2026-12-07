using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;

namespace FFXIVPatchParser.Desktop;

public sealed class WorkspaceNavigationButton : RadioButton
{
    protected override void OnClick()
    {
        var wasChecked = IsChecked == true;
        base.OnClick();
        if (wasChecked && Window.GetWindow(this) is MainWindow window)
            window.ToggleWorkspaceDirectory(this);
    }
}

public partial class MainWindow
{
    private const int HistoryLimit = 80;
    private readonly List<NavigationLocation> backHistory = [], forwardHistory = [];
    private RadioButton? activeNavigation;
    private bool restoringNavigation;

    private sealed record NavigationLocation(RadioButton Page, string? Table = null, RowKey? Row = null,
        int Column = -1, string? ImagePath = null, bool NewSide = false, ImagePage ImageMode = ImagePage.Textures,
        bool ResearchTables = false, LocalFileSystemMode FileSystemMode = LocalFileSystemMode.Assets,
        LocalCodeMode CodeMode = LocalCodeMode.Symbols);

    private NavigationLocation CaptureNavigation()
    {
        var page = activeNavigation ?? PatchNav;
        if (page == LocalFilesNav) return new(page, FileSystemMode: SqPackView.FileSystemMode);
        if (page == LocalCodeNav) return new(page, CodeMode: SqPackView.CodeMode);
        if (page == SqPackNav)
        {
            if (SqPackView.IsResearchTableMode) return new(page, ResearchTables: true);
            var (row, column) = SqPackView.CurrentTableCell();
            return new(page, SqPackView.CurrentTableName, row, column);
        }
        if (page == DiffNav && DiffGrid.CurrentCell.Item is DiffLine line)
        {
            var column = int.TryParse(DiffGrid.CurrentCell.Column?.SortMemberPath, out var position) ? position : -1;
            return new(page, CurrentDiffTableName, line.Row.Key, column, NewSide: line.Label.StartsWith('+'));
        }
        if (page == DiffNav) return new(page, CurrentDiffTableName);
        if (page == LocalImagesNav)
        {
            var mode = IconPageTab.IsChecked == true ? ImagePage.Icons :
                UldPageTab.IsChecked == true ? ImagePage.Uld : ImagePage.Textures;
            return new(page, ImagePath: mode == ImagePage.Textures ? SqPackView.CurrentTexturePath : null, ImageMode: mode);
        }
        return new(page);
    }

    private void RememberNavigation()
    {
        if (restoringNavigation) return;
        PushLocation(backHistory, CaptureNavigation());
        forwardHistory.Clear();
        UpdateHistoryButtons();
    }

    private static void PushLocation(List<NavigationLocation> history, NavigationLocation location)
    {
        if (history.Count > 0 && history[^1] == location) return;
        if (history.Count == HistoryLimit) history.RemoveAt(0);
        history.Add(location);
    }

    private void UpdateHistoryButtons()
    {
        BackButton.IsEnabled = !restoringNavigation && operation == null && backHistory.Count > 0;
        ForwardButton.IsEnabled = !restoringNavigation && operation == null && forwardHistory.Count > 0;
    }

    private async void NavigateBack(object sender, RoutedEventArgs e) => await MoveInHistory(backHistory, forwardHistory);
    private async void NavigateForward(object sender, RoutedEventArgs e) => await MoveInHistory(forwardHistory, backHistory);

    private async void NavigationKeys(object sender, KeyEventArgs e)
    {
        if (TryWorkspaceQuickInput(e)) return;
        if (activeNavigation == LocalCodeNav && SqPackView.TryHandleCodeTab(e)) return;
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.T)
        {
            e.Handled = true;
            if (!e.IsRepeat) await ReopenLastClosedEditorAsync();
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F4)
        {
            e.Handled = true;
            await CloseWorkspaceEditorAsync();
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.Alt || e.SystemKey is not (Key.Left or Key.Right)) return;
        e.Handled = true;
        if (e.SystemKey == Key.Left) await MoveInHistory(backHistory, forwardHistory);
        else await MoveInHistory(forwardHistory, backHistory);
    }

    private async Task MoveInHistory(List<NavigationLocation> source, List<NavigationLocation> opposite)
    {
        if (restoringNavigation || operation != null) return;
        var current = CaptureNavigation();
        while (source.Count > 0 && source[^1] == current) source.RemoveAt(source.Count - 1);
        if (source.Count == 0)
        {
            UpdateHistoryButtons();
            return;
        }
        var destination = source[^1];
        source.RemoveAt(source.Count - 1);
        PushLocation(opposite, current);
        restoringNavigation = true;
        UpdateHistoryButtons();
        try
        {
            CloseCellDetails();
            await SqPackView.WaitForCurrentWorkAsync();
            destination.Page.IsChecked = true;
            if (destination.Page == SqPackNav)
            {
                (destination.ResearchTables ? ResearchTablePageTab : NativeTablePageTab).IsChecked = true;
                if (!destination.ResearchTables)
                    await SqPackView.RestoreTableLocationAsync(destination.Table, destination.Row, destination.Column);
            }
            else if (destination.Page == LocalFilesNav)
            {
                var tab = destination.FileSystemMode switch
                {
                    LocalFileSystemMode.Game => LocalGameFilesTab,
                    _ => LocalAssetFilesTab
                };
                tab.IsChecked = true;
            }
            else if (destination.Page == LocalCodeNav)
            {
                CodeTab(destination.CodeMode).IsChecked = true;
            }
            else if (destination.Page == DiffNav)
            {
                if (destination.Table is { } compared)
                {
                    await OpenDiffTableAsync(compared);
                    if (CurrentDiffTableName == compared && destination.Row is { } row)
                        RestoreDiffCell(row, destination.Column, destination.NewSide);
                }
                else
                {
                    SaveDiffTableTab();
                    ClearActiveDiffTable();
                    RenderDiffTableTabs();
                }
            }
            else if (destination.Page == LocalImagesNav)
            {
                var tab = destination.ImageMode switch
                {
                    ImagePage.Icons => IconPageTab,
                    ImagePage.Uld => UldPageTab,
                    _ => TexturePageTab
                };
                tab.IsChecked = true;
                if (destination.ImageMode == ImagePage.Textures)
                    await SqPackView.RestoreTextureLocationAsync(destination.ImagePath);
            }
        }
        catch (Exception ex) { SetStatus("无法恢复位置：" + ex.Message, true); }
        finally
        {
            restoringNavigation = false;
            UpdateHistoryButtons();
        }
    }

    private void RestoreDiffCell(RowKey row, int column, bool newSide)
    {
        var line = DiffGrid.Items.OfType<DiffLine>().FirstOrDefault(item => item.Row.Key == row && item.Label.StartsWith('+') == newSide);
        if (line == null || DiffGrid.Columns.Count == 0) return;
        var gridColumn = DiffGrid.Columns.FirstOrDefault(item => item.SortMemberPath == column.ToString()) ?? DiffGrid.Columns[0];
        var cell = new DataGridCellInfo(line, gridColumn);
        DiffGrid.ScrollIntoView(line, gridColumn);
        DiffGrid.CurrentCell = cell;
        DiffGrid.SelectedCells.Clear();
        DiffGrid.SelectedCells.Add(cell);
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void CloseWindow(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);
    private void MaximizeWindow(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (MaximizeButton == null) return;
        var maximized = WindowState == WindowState.Maximized;
        var frame = SystemParameters.WindowResizeBorderThickness;
        WindowContent.Margin = maximized ? new Thickness(Math.Max(8, frame.Left), Math.Max(8, frame.Top),
            Math.Max(8, frame.Right), Math.Max(8, frame.Bottom)) : default;
        WindowChrome.GetWindowChrome(this).CaptionHeight = 38 + WindowContent.Margin.Top;
        UpdateWindowFillClip();
        MaximizeGlyph.Data = Geometry.Parse(maximized ? "M 4.5,4.5 H 12 V 12 H 4.5 Z M 2,9.5 V 2 H 9.5 V 4.5" : "M 2,2 H 12 V 12 H 2 Z");
        MaximizeButton.ToolTip = maximized ? "还原窗口" : "最大化";
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, (string)MaximizeButton.ToolTip);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateWindowFillClip();
    }

    private void UpdateWindowFillClip()
    {
        if (WindowContent == null || WindowOutline == null) return;
        if (usesSystemWindowFrame)
        {
            WindowContent.Clip = null;
            WindowOutline.Visibility = Visibility.Collapsed;
            return;
        }
        if (WindowState != WindowState.Normal)
        {
            WindowContent.Clip = null;
            return;
        }
        // 填充延伸到描边中心线，由最上层描边覆盖边缘，四角共用同一轮廓。
        var dpi = VisualTreeHelper.GetDpi(WindowOutline);
        var thickness = WindowOutline.BorderThickness;
        var left = Math.Round(thickness.Left * dpi.DpiScaleX) / dpi.DpiScaleX / 2;
        var right = Math.Round(thickness.Right * dpi.DpiScaleX) / dpi.DpiScaleX / 2;
        var top = Math.Round(thickness.Top * dpi.DpiScaleY) / dpi.DpiScaleY / 2;
        var bottom = Math.Round(thickness.Bottom * dpi.DpiScaleY) / dpi.DpiScaleY / 2;
        // WindowChrome 将圆角值传作 Win32 椭圆直径，需按描边外半径的两倍设置。
        // https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Shell/WindowChromeWorker.cs
        WindowChrome.GetWindowChrome(this).CornerRadius = new CornerRadius(2 * (WindowOutline.CornerRadius.TopLeft + left));
        var bounds = new Rect(left, top, Math.Max(0, WindowContent.ActualWidth - left - right),
            Math.Max(0, WindowContent.ActualHeight - top - bottom));
        var clip = new RectangleGeometry(bounds, WindowOutline.CornerRadius.TopLeft, WindowOutline.CornerRadius.TopLeft);
        clip.Freeze();
        WindowContent.Clip = clip;
    }

    private void CenterCaptionText(object sender, SizeChangedEventArgs e)
    {
        if (sender is not TextBlock title) return;
        var typeface = new Typeface(title.FontFamily, title.FontStyle, title.FontWeight, title.FontStretch);
        var text = new FormattedText(title.Text, CultureInfo.CurrentUICulture, title.FlowDirection, typeface,
            title.FontSize, title.Foreground, VisualTreeHelper.GetDpi(title).PixelsPerDip);
        var ink = text.BuildGeometry(default).Bounds;
        if (!ink.IsEmpty) title.RenderTransform = new TranslateTransform(0, e.NewSize.Height / 2 - ink.Y - ink.Height / 2);
    }
}
