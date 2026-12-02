using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private sealed record LookupRow(uint? Rva, long? FileOffset, bool Executable, string Type, string Caption, string Preview)
    {
        public string Address => Rva is { } rva ? Hex(rva) : "";
        public string Offset => FileOffset is { } offset ? Hex(offset) : "";
    }

    private string byteLookupQuery = "", signatureLookupQuery = "";

    private void OpenByteLookup(object sender, RoutedEventArgs e) => SearchBinary(signatures: false);
    private void OpenSignatureLookup(object sender, RoutedEventArgs e) => SearchBinary(signatures: true);
    private void OpenSelectedReferences(object sender, RoutedEventArgs e) => ShowAddressReferences(AddressForCodeOperation());

    private void SearchBinary(bool signatures)
    {
        if (index is not { } current) return;
        ShowLookup(signatures ? "按签名查找地址" : "查找字节",
            signatures ? signatureLookupQuery : byteLookupQuery,
            (query, token) => current.FindBinaryPattern(query, signatures, 1001, token)
                .Select(hit => new LookupRow(hit.Rva, hit.FileOffset, signatures && hit.Executable, hit.Section, "", hit.Bytes)).ToArray(),
            query => { if (signatures) signatureLookupQuery = query; else byteLookupQuery = query; },
            allowHexAlternate: signatures);
    }

    private void ShowAddressReferences(uint? address)
    {
        if (index is not { } current || address is not { } target) return;
        var active = analysis;
        var name = LocalSymbolName(target) ?? current.FindSymbolNames(target).FirstOrDefault();
        ShowLookup(name == null ? $"引用 · {Hex(target)}" : $"引用 · {name} · {Hex(target)}", null,
            (_, token) => current.ReadAddressReferences(target, active, token)
                .Select(row => new LookupRow(row.Rva, null, true, row.Kind,
                    LocalSymbolName(row.FunctionRva) ?? row.Function, row.Instruction)).ToArray());
    }

    private void ShowLookup(string title, string? initialQuery, Func<string, CancellationToken, LookupRow[]> read,
        Action<string>? rememberQuery = null, bool allowHexAlternate = false)
    {
        var sourceIndex = index;
        var results = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow, HeadersVisibility = DataGridHeadersVisibility.Column,
            EnableRowVirtualization = true, EnableColumnVirtualization = true, Margin = new Thickness(0, 4, 0, 0)
        };
        results.SetResourceReference(StyleProperty, "WorkspaceTableGrid");
        AddColumn("RVA", nameof(LookupRow.Address), 100);
        if (initialQuery != null) AddColumn("文件偏移", nameof(LookupRow.Offset), 105);
        AddColumn(initialQuery == null ? "类型" : "节", nameof(LookupRow.Type), 88);
        if (initialQuery == null) AddColumn("函数", nameof(LookupRow.Caption), 225);
        results.Columns.Add(new DataGridTextColumn { Header = initialQuery == null ? "指令" : "匹配字节",
            Binding = new Binding(nameof(LookupRow.Preview)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

        var dock = new DockPanel { Margin = new Thickness(12) };
        var bar = new DockPanel { LastChildFill = true };
        var status = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0) };
        var jump = MakeButton(initialQuery != null && !allowHexAlternate ? "打开 Hex" : "打开位置");
        jump.IsEnabled = false;
        var hex = MakeButton("查看 Hex");
        hex.IsEnabled = false;
        hex.Visibility = allowHexAlternate ? Visibility.Visible : Visibility.Collapsed;
        var close = MakeButton("关闭");
        close.IsCancel = true;
        buttons.Children.Add(jump);
        buttons.Children.Add(hex);
        buttons.Children.Add(close);
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(status, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        dock.Children.Add(bar);
        dock.Children.Add(status);
        dock.Children.Add(buttons);
        dock.Children.Add(results);
        CancellationTokenSource? request = null;
        TextBox? field = null;
        Button? find = null;
        if (initialQuery != null)
        {
            find = MakeButton("查找");
            DockPanel.SetDock(find, Dock.Right);
            field = new TextBox { Text = initialQuery, MaxLength = 8192, Margin = new Thickness(0, 0, 4, 0),
                Tag = "十六进制字节，可用 ? 或 ?? 通配" };
            field.SetResourceReference(StyleProperty, "SearchTextBox");
            System.Windows.Automation.AutomationProperties.SetName(field, "十六进制字节或签名");
            bar.Children.Add(find);
            bar.Children.Add(field);
            find.Click += (_, _) => Start();
            field.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                Start();
            };
        }

        LookupRow? chosen = null;
        bool openInHex = false;
        var window = new Window
        {
            Title = title, Owner = Window.GetWindow(this), Content = dock, Width = 740, Height = 455,
            MinWidth = 500, MinHeight = 270, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        results.SelectionChanged += (_, _) =>
        {
            jump.IsEnabled = results.SelectedItem is LookupRow;
            hex.IsEnabled = results.SelectedItem is LookupRow { FileOffset: not null };
        };
        results.MouseDoubleClick += (_, e) =>
        {
            if (ClickedRow(results, e)) OpenSelected();
        };
        results.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            OpenSelected();
        };
        jump.Click += (_, _) => OpenSelected();
        hex.Click += (_, _) => { openInHex = true; OpenSelected(); };
        window.Loaded += (_, _) =>
        {
            field?.Focus();
            field?.SelectAll();
            if (field == null) Start();
        };
        window.Closed += (_, _) => request?.Cancel();
        window.ShowDialog();
        if (chosen == null || !ReferenceEquals(sourceIndex, index)) return;
        if (!openInHex && chosen.Executable && chosen.Rva is { } address) FollowAddress(address);
        else if (chosen.FileOffset is { } offset) RequestBytes(chosen.Rva ?? 0, offset);

        void OpenSelected()
        {
            if (results.SelectedItem is not LookupRow selected) return;
            chosen = selected;
            window.DialogResult = true;
        }

        async void Start()
        {
            request?.Cancel();
            request = new CancellationTokenSource();
            var active = request;
            var token = active.Token;
            string query = field?.Text.Trim() ?? "";
            if (find != null) find.IsEnabled = false;
            results.ItemsSource = null;
            SetStatus("正在查找…");
            try
            {
                var found = await Task.Run(() => read(query, token), token);
                if (token.IsCancellationRequested) return;
                rememberQuery?.Invoke(query);
                results.ItemsSource = initialQuery == null ? found : found.Take(1000).ToArray();
                results.SelectedIndex = found.Length > 0 ? 0 : -1;
                SetStatus(found.Length switch
                {
                    > 1000 when initialQuery != null => "显示前 1,000 条匹配结果，可以增加固定字节缩小范围。",
                    0 => initialQuery == null ? "在已解码的代码范围内未找到静态引用。" : "未找到匹配的字节序列。",
                    _ => ""
                });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (!token.IsCancellationRequested) { SetStatus(ex.Message); }
            finally
            {
                if (ReferenceEquals(request, active))
                {
                    request = null;
                    if (find != null) find.IsEnabled = true;
                }
                active.Dispose();
            }
        }

        void SetStatus(string value)
        {
            status.Text = value;
            status.Visibility = value.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        void AddColumn(string header, string binding, double width) =>
            results.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(binding), Width = width });

        static Button MakeButton(string title)
        {
            var button = new Button { Content = title };
            button.SetResourceReference(StyleProperty, "PreviewToolbarButton");
            return button;
        }
    }

    private bool HandleWorkspaceKey(object sender, KeyEventArgs e)
    {
        if (e.Handled || index == null || e.OriginalSource is TextBox or ComboBoxItem) return false;
        var modifiers = e.KeyboardDevice.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var editor = currentPage == "cpp" ? CppEditor : currentPage == "reviewedCpp" ? ReviewedCppEditor : null;
        bool useDirectory = sender == FunctionList;
        if (key == Key.B && (modifiers == ModifierKeys.Alt || modifiers == (ModifierKeys.Alt | ModifierKeys.Shift)))
        {
            e.Handled = true;
            SearchBinary(signatures: modifiers.HasFlag(ModifierKeys.Shift));
        }
        else if (modifiers == ModifierKeys.None && key is Key.N or Key.X)
        {
            e.Handled = true;
            uint? address = AddressForCodeOperation(editor, useDirectory, rename: key == Key.N);
            if (key == Key.N) RenameAddress(address); else ShowAddressReferences(address);
        }
        else if (key == Key.OemSemicolon && modifiers == ModifierKeys.Shift && !useDirectory)
        {
            if (editor != null) EditCppCommentAt(editor, editor.CaretLine);
            else if (AssemblyRows.SelectedItem is AssemblyRow row) UpdateAssemblyComment(row);
            else return false;
            e.Handled = true;
        }
        return e.Handled;
    }
}
