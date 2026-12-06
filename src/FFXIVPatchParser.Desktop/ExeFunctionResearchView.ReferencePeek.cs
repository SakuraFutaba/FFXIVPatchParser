using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private Popup? referencePeek;

    private async void ShowReferencePeek(string title, ClientFunctionIndex current, Func<CancellationToken, LookupRow[]> read)
    {
        if (referencePeek != null) referencePeek.IsOpen = false;
        using var request = new CancellationTokenSource();
        var token = request.Token;
        var status = new TextBlock { Text = "正在查找引用…", TextWrapping = TextWrapping.Wrap, Margin = new(10, 8, 10, 4) };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var preview = new RichTextBox(new FlowDocument { PagePadding = new(0) })
        {
            IsReadOnly = true, BorderThickness = new(0), Background = Brushes.Transparent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(10), Visibility = Visibility.Collapsed
        };
        preview.SetResourceReference(Control.FontFamilyProperty, "DisassemblyFont");
        preview.SetResourceReference(Control.FontSizeProperty, "DisassemblyTableFontSize");
        preview.SetResourceReference(Control.FontWeightProperty, "DisassemblyFontWeight");
        FontPreferences.SetUseDisassemblyTypography(preview, true);
        AutomationProperties.SetName(preview, "引用位置的汇编");
        var list = new ListBox { BorderThickness = new(1, 0, 0, 0) };
        AutomationProperties.SetName(list, "引用所在函数");
        var listContent = new DataTemplate(typeof(LookupRow));
        var item = new FrameworkElementFactory(typeof(TextBlock));
        item.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(LookupRow.Caption)));
        item.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(nameof(LookupRow.Address)));
        item.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        listContent.VisualTree = item;
        list.ItemTemplate = listContent;
        var previewPane = new Grid();
        previewPane.Children.Add(preview);
        previewPane.Children.Add(status);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new(2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        grid.Children.Add(previewPane);
        Grid.SetColumn(list, 1);
        grid.Children.Add(list);

        var close = new Button { Content = "关闭引用", ToolTip = "关闭引用 (Esc)", Margin = new(4) };
        close.SetResourceReference(StyleProperty, "WorkspaceCloseIconButton");
        AutomationProperties.SetName(close, "关闭引用");
        var header = new DockPanel { MinHeight = 32 };
        header.SetResourceReference(Panel.BackgroundProperty, "ShellRaised");
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        DockPanel.SetDock(header, Dock.Top);
        var caption = new TextBlock { Text = title, ToolTip = title, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 4, 0) };
        header.Children.Add(caption);
        var body = new DockPanel { Width = Math.Clamp(ActualWidth - 24, 320, 940), Height = Math.Clamp(ActualHeight * .55, 220, 480) };
        body.Children.Add(header);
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
            SetPreviewStatus($"正在加载 {row.Address} 的汇编…");
            using var pending = new CancellationTokenSource();
            previewRequest = pending;
            try
            {
                var lines = await Task.Run(() =>
                {
                    var instructions = current.DisassembleManual(rva, pending.Token).Instructions;
                    int position = instructions.TakeWhile(ins => ins.Rva < rva).Count();
                    return instructions.Skip(Math.Max(0, position - 4)).Take(10).ToArray();
                }, pending.Token);
                if (pending.IsCancellationRequested || !popup.IsOpen) return;
                if (lines.Length == 0) SetPreviewStatus($"未找到 {row.Address} 的汇编指令。");
                else RenderPreview(lines, rva);
            }
            catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.IO.IOException)
            {
                System.Diagnostics.Debug.WriteLine(ex.Message);
                if (!pending.IsCancellationRequested && popup.IsOpen) SetPreviewStatus($"无法读取 {row.Address} 的汇编。");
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
                    caption.Text = $"{title} · {found.Length:N0} 处引用";
                    caption.ToolTip = caption.Text;
                    list.ItemsSource = found;
                    list.SelectedIndex = found.Length == 0 ? -1 : 0;
                    if (found.Length == 0) SetPreviewStatus("在已解码的代码范围内未找到静态引用。");
                    else list.Focus();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (!token.IsCancellationRequested) { SetPreviewStatus(ex.Message); }
        // 关闭事件会取消后台请求，等该事件完成后再释放令牌源。
        await closed.Task;

        void SetPreviewStatus(string message)
        {
            preview.Visibility = Visibility.Collapsed;
            status.Text = message;
            status.Visibility = Visibility.Visible;
        }

        void RenderPreview(IReadOnlyList<ClientFunctionInstruction> lines, uint referenceRva)
        {
            preview.Document.Blocks.Clear();
            bool hexadecimal = AssemblyNumberFormatIndex != 1;
            int addressWidth = lines.Max(instruction => Hex(instruction.Rva).Length);
            foreach (var instruction in lines)
            {
                var paragraph = new Paragraph { Margin = new(0) };
                bool isReference = instruction.Rva == referenceRva;
                if (isReference) paragraph.SetResourceReference(TextElement.BackgroundProperty, "ControlSelection");
                paragraph.Inlines.Add(new Run((isReference ? "› " : "  ") + Hex(instruction.Rva).PadRight(addressWidth) + "  "));
                var tokens = FormatAssemblyNumbers(current.FormatInstruction(instruction, hexadecimal, LocalSymbolName,
                        ClientFunctionIndex.DefaultInstructionOperandColumn),
                    assemblyRadices.GetValueOrDefault(instruction.Rva))!;
                AssemblySyntaxText.AppendContent(paragraph.Inlines, tokens, GetAssemblyComment(instruction.Rva));
                preview.Document.Blocks.Add(paragraph);
            }
            status.Visibility = Visibility.Collapsed;
            preview.Visibility = Visibility.Visible;
            preview.ScrollToHome();
        }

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
        var rename = new MenuItem { Header = "重命名" };
        rename.Click += (_, _) => RenameAddress(choice.Rva);
        menu.Items.Add(rename);
        menu.Items.Add(new Separator());
        menu.Items.Add(PathTreeView.CopyMenuItem(this, "复制原始函数名", choice.Directory.Name));
        if (choice.Alias != null) menu.Items.Add(PathTreeView.CopyMenuItem(this, "复制当前函数名", choice.Name));
        menu.Items.Add(PathTreeView.CopyMenuItem(this, "复制 RVA", choice.Address));
        menu.IsOpen = true;
        e.Handled = true;
    }
}
