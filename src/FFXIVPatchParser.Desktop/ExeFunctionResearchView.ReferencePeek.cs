using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private Popup? referencePeek;

    private async void ShowReferencePeek(string title, ClientFunctionIndex current, Func<CancellationToken, LookupRow[]> read)
    {
        if (referencePeek != null) referencePeek.IsOpen = false;
        using var request = new CancellationTokenSource();
        var token = request.Token;
        var status = new TextBlock { Text = "正在查找引用…", Margin = new(10, 8, 10, 4) };
        var preview = new TextBox { IsReadOnly = true, BorderThickness = new(0), TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(10) };
        preview.SetResourceReference(Control.FontFamilyProperty, "DisassemblyFont");
        var list = new ListBox();
        var listContent = new DataTemplate(typeof(LookupRow));
        var item = new FrameworkElementFactory(typeof(TextBlock));
        item.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(LookupRow.Caption)));
        item.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(nameof(LookupRow.Address)));
        item.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        listContent.VisualTree = item;
        list.ItemTemplate = listContent;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new(2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        grid.Children.Add(preview);
        Grid.SetColumn(list, 1);
        grid.Children.Add(list);

        var close = new Button { Content = "关闭", Margin = new(4) };
        close.SetResourceReference(StyleProperty, "PreviewToolbarButton");
        var header = new DockPanel();
        header.SetResourceReference(Panel.BackgroundProperty, "ShellRaised");
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 4, 0) });
        var body = new DockPanel { Width = Math.Clamp(ActualWidth - 24, 320, 940), Height = Math.Clamp(ActualHeight * .55, 220, 480) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(status, Dock.Top);
        body.Children.Add(header);
        body.Children.Add(status);
        body.Children.Add(grid);
        var surface = new Border { Child = body, BorderThickness = new(1), CornerRadius = new(6) };
        surface.SetResourceReference(Border.BackgroundProperty, "WorkspaceSurface");
        surface.SetResourceReference(Border.BorderBrushProperty, "ShellBorder");
        var popup = new Popup { Child = surface, PlacementTarget = this, Placement = PlacementMode.Center, StaysOpen = false, AllowsTransparency = true };
        referencePeek = popup;
        CancellationTokenSource? previewRequest = null;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IsVisibleChanged += HidePeekWhenInactive;
        popup.Closed += (_, _) =>
        {
            request.Cancel();
            previewRequest?.Cancel();
            IsVisibleChanged -= HidePeekWhenInactive;
            if (ReferenceEquals(referencePeek, popup)) referencePeek = null;
            closed.TrySetResult();
        };
        close.Click += (_, _) => popup.IsOpen = false;
        surface.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { popup.IsOpen = false; e.Handled = true; }
            if (e.Key == Key.Enter && list.SelectedItem != null) { Jump(); e.Handled = true; }
        };
        list.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject hit && ItemsControl.ContainerFromElement(list, hit) is ListBoxItem) Jump();
        };
        list.SelectionChanged += async (_, _) =>
        {
            previewRequest?.Cancel();
            if (list.SelectedItem is not LookupRow { Rva: { } rva } row) return;
            preview.Text = $"{row.Address}    {row.Preview}";
            using var pending = new CancellationTokenSource();
            previewRequest = pending;
            try
            {
                var lines = await Task.Run(() =>
                {
                    var instructions = current.DisassembleManual(rva, pending.Token).Instructions;
                    int position = instructions.TakeWhile(ins => ins.Rva < rva).Count();
                    return string.Join(Environment.NewLine, instructions.Skip(Math.Max(0, position - 4)).Take(10)
                        .Select(ins => $"{(ins.Rva == rva ? '›' : ' ')} {Hex(ins.Rva)}    {ins.Text}"));
                }, pending.Token);
                if (!pending.IsCancellationRequested && popup.IsOpen && lines.Length != 0) preview.Text = lines;
            }
            catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.IO.IOException)
            {
                System.Diagnostics.Debug.WriteLine(ex.Message);
            }
            finally { if (ReferenceEquals(previewRequest, pending)) previewRequest = null; }
        };
        popup.IsOpen = true;
        close.Focus();
        try
        {
            var found = await Task.Run(() => read(token), token);
            if (!token.IsCancellationRequested && popup.IsOpen)
            {
                if (!ReferenceEquals(index, current)) popup.IsOpen = false;
                else
                {
                    list.ItemsSource = found;
                    list.SelectedIndex = found.Length == 0 ? -1 : 0;
                    status.Text = found.Length == 0 ? "在已解码的代码范围内未找到静态引用。" : $"{found.Length:N0} 处引用";
                    if (found.Length != 0) list.Focus();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (!token.IsCancellationRequested) { status.Text = ex.Message; }
        // 关闭事件会取消后台请求，等该事件完成后再释放令牌源。
        await closed.Task;

        void Jump()
        {
            if (!ReferenceEquals(index, current) || list.SelectedItem is not LookupRow { Rva: { } rva }) return;
            popup.IsOpen = false;
            FollowAddress(rva);
        }

        void HidePeekWhenInactive(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is false) popup.IsOpen = false;
        }
    }

    private void FunctionDirectoryCopyMenu(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject hit ||
            ItemsControl.ContainerFromElement(FunctionList, hit) is not ListBoxItem { DataContext: FunctionChoice choice } item) return;
        var menu = new ContextMenu { PlacementTarget = item, Placement = PlacementMode.MousePoint };
        menu.Items.Add(PathTreeView.CopyMenuItem("复制原始函数名", choice.Directory.Name));
        if (choice.Alias != null) menu.Items.Add(PathTreeView.CopyMenuItem("复制当前函数名", choice.Name));
        menu.Items.Add(PathTreeView.CopyMenuItem("复制 RVA", choice.Address));
        menu.IsOpen = true;
        e.Handled = true;
    }
}
