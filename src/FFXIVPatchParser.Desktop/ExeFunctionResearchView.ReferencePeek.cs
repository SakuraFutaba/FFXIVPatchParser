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
    private int referencePeekRequest;

    private void ImageReferencesRequested(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not AssemblySyntaxText text) return;
        if (ReferenceEquals(text, CppEditor.ReferenceLens) && analysis is { } function)
        {
            ShowAddressReferences(function.Entry.Rva, new(Element: text));
            e.Handled = true;
            return;
        }
        if (text.DataContext is not AssemblyRow { ImageRow: { } row } assembly) return;
        var anchor = ReferenceEquals(text, ImageStickyFunctionName) ? new ReferencePeekAnchor(Element: text) : new(Row: assembly);
        bool jumps = e.RoutedEvent == AssemblySyntaxText.JumpRequestedEvent;
        if (index is not { } current || imageListing is not { } listing ||
            (row.FunctionDeclaration?.Rva ?? row.Rva) is not uint target) return;
        int length = row.FunctionDeclaration != null || row.Instruction != null ? 1 : row.Length;
        ShowIndexedReferences(current, listing, target, length, anchor, jumps);
        e.Handled = true;
    }

    private void ShowIndexedReferences(ClientFunctionIndex current, ClientFunctionIndex.ImageListing listing, uint target, int length,
        ReferencePeekAnchor anchor, bool jumps = false)
    {
        var name = current.FindStringLiteral(target) ?? LocalSymbolName(target) ?? current.FindVerifiedSymbolName(target);
        string kind = jumps ? "跳转" : "引用";
        ShowReferencePeek(name == null ? $"{kind} {Hex(target)}" : $"{kind} {name}（{Hex(target)}）", current,
            token => (jumps ? listing.ReadIncomingJumps(target, length, token) : listing.ReadIncomingReferences(target, length, token)).Select(reference =>
            {
                int sourceIndex = listing.FindRva(reference.SiteRva);
                var source = listing[sourceIndex];
                bool code = source.Instruction != null;
                string? caption = code ? current.FindFunction(reference.SiteRva)?.Name : current.FindSymbolNames(reference.SiteRva).FirstOrDefault();
                uint site = source.Instruction?.Rva ?? reference.SiteRva;
                string label = jumps ? $"{current.ImageBase + site:X} · {caption ?? source.Section}" :
                    caption ?? $"{source.Section} · {Hex(reference.SiteRva)}";
                return new LookupRow(site, source.FileOffset, code, code ? "指令" : "指针", label, source.Text);
            }).ToArray(), anchor, jumps);
    }

    private async void ShowReferencePeek(string title, ClientFunctionIndex current, Func<CancellationToken, LookupRow[]> read,
        ReferencePeekAnchor anchor, bool jumps = false)
    {
        if (referencePeek != null) referencePeek.IsOpen = false;
        int generation = ++referencePeekRequest;
        string kind = jumps ? "跳转" : "引用";
        double top = await GetReferencePeekTop(anchor);
        if (generation != referencePeekRequest || stopped || !IsVisible || !ReferenceEquals(index, current)) return;
        var listing = imageListing;
        EndPointerHover();
        using var request = new CancellationTokenSource();
        var token = request.Token;
        var status = new TextBlock { Text = $"正在查找{kind}…", TextWrapping = TextWrapping.Wrap, Margin = new(10, 8, 10, 4) };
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
        AutomationProperties.SetName(preview, $"{kind}来源的汇编");
        var list = new ListBox { BorderThickness = new(1, 0, 0, 0) };
        AutomationProperties.SetName(list, $"{kind}来源");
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

        var close = new Button { Content = $"关闭{kind}", ToolTip = $"关闭{kind} (Esc)", Margin = new(4) };
        close.SetResourceReference(StyleProperty, "WorkspaceCloseIconButton");
        AutomationProperties.SetName(close, $"关闭{kind}");
        var header = new DockPanel { MinHeight = 32 };
        header.SetResourceReference(Panel.BackgroundProperty, "ShellRaised");
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        DockPanel.SetDock(header, Dock.Top);
        var caption = new TextBlock { Text = title, ToolTip = title, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 4, 0) };
        header.Children.Add(caption);
        var body = new DockPanel
        {
            Width = Math.Clamp(ActualWidth - 24, 1, 940),
            Height = Math.Min(Math.Clamp(ActualHeight * .52, 100, 480), Math.Max(100, ActualHeight - top - 2))
        };
        body.Children.Add(header);
        body.Children.Add(grid);
        var surface = new Border { Child = body, BorderThickness = new(1), CornerRadius = new(6) };
        surface.SetResourceReference(Border.BackgroundProperty, "WorkspaceSurface");
        surface.SetResourceReference(Border.BorderBrushProperty, "ShellBorder");
        var popup = new Popup
        {
            Child = surface, PlacementTarget = this, Placement = PlacementMode.Relative,
            HorizontalOffset = (ActualWidth - body.Width - 2) / 2, VerticalOffset = top,
            StaysOpen = false, AllowsTransparency = true
        };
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
            if (!row.Executable)
            {
                SetPreviewStatus($"{row.Address}  {row.Preview}");
                return;
            }
            SetPreviewStatus($"正在加载 {row.Address} 的汇编…");
            using var pending = new CancellationTokenSource();
            previewRequest = pending;
            try
            {
                var lines = await Task.Run(() => ReadPeekInstructions(current, listing, rva, pending.Token), pending.Token);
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
                    caption.Text = $"{title} · {found.Length:N0} 处{kind}";
                    caption.ToolTip = caption.Text;
                    list.ItemsSource = found;
                    list.SelectedIndex = found.Length == 0 ? -1 : 0;
                    if (found.Length == 0) SetPreviewStatus(jumps ? "未找到跳转来源。" : "未找到静态引用。");
                    else list.Focus();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested && popup.IsOpen) SetPreviewStatus(ex.Message); }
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
                        ClientFunctionIndex.DefaultInstructionOperandColumn, showMemoryInitialValue: listing != null),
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

    private static ClientFunctionInstruction[] ReadPeekInstructions(ClientFunctionIndex current,
        ClientFunctionIndex.ImageListing? listing, uint rva, CancellationToken token)
    {
        int site = listing?.FindInstructionRow(rva) ?? -1;
        if (listing != null && site >= 0)
        {
            var lines = new List<ClientFunctionInstruction>(10);
            for (int row = Math.Max(0, site - 4); row < Math.Min(listing.Count, site + 6); row++)
            {
                token.ThrowIfCancellationRequested();
                if (listing[row].Instruction is { } instruction) lines.Add(instruction);
            }
            return lines.ToArray();
        }
        var instructions = current.DisassembleManual(rva, token).Instructions;
        int position = instructions.TakeWhile(ins => ins.Rva < rva).Count();
        return instructions.Skip(Math.Max(0, position - 4)).Take(10).ToArray();
    }

    private void FunctionDirectoryCopyMenu(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject hit ||
            ItemsControl.ContainerFromElement(FunctionList, hit) is not ListBoxItem { DataContext: FunctionChoice choice } item) return;
        var menu = new ContextMenu { PlacementTarget = item, Placement = PlacementMode.MousePoint };
        if (!choice.NeedsReview)
        {
            var rename = new MenuItem { Header = "重命名" };
            rename.Click += (_, _) => RenameAddress(choice.Rva);
            menu.Items.Add(rename);
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(PathTreeView.CopyMenuItem(this, choice.SymbolKind == 1 ? "复制原始函数名" : "复制原始名称", choice.Directory.Name));
        if (choice.Alias != null) menu.Items.Add(PathTreeView.CopyMenuItem(this, "复制当前函数名", choice.Name));
        if (!choice.NeedsReview) menu.Items.Add(PathTreeView.CopyMenuItem(this, "复制 RVA", choice.Address));
        else menu.Items.Add(PathTreeView.CopyMenuItem(this, "复制复核依据", choice.ReviewEvidence!));
        menu.IsOpen = true;
        e.Handled = true;
    }
}
