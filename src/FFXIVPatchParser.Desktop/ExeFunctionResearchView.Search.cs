using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private readonly Dictionary<ExeSearchKind, string> exeSearchQueries = [];

    private void OpenExeSearch(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement owner) return;
        var menu = new ContextMenu { PlacementTarget = owner, Placement = PlacementMode.Bottom };
        foreach (var (kind, title, shortcut) in new[]
        {
            (ExeSearchKind.Signature, "查找签名", "Alt+B"),
            (ExeSearchKind.Text, "查找文本", "Alt+T"),
            (ExeSearchKind.Value, "查找数值", "Alt+I")
        })
        {
            var item = new MenuItem { Header = title, InputGestureText = shortcut };
            item.Click += (_, _) => ShowExeSearch(kind);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void ShowExeSearch(ExeSearchKind kind)
    {
        if (index is not { } current) return;
        string title = kind switch { ExeSearchKind.Text => "查找文本", ExeSearchKind.Value => "查找数值", _ => "查找签名" };
        var field = new TextBox
        {
            Text = exeSearchQueries.GetValueOrDefault(kind) ?? "",
            MaxLength = 8192, MinWidth = 165, Margin = new Thickness(0, 0, 4, 0),
            Tag = kind switch
            {
                ExeSearchKind.Text => "指令、符号、注释或字符串",
                ExeSearchKind.Value => "十进制、0x 十六进制、0b 二进制",
                _ => "十六进制字节序列，? 可通配"
            }
        };
        field.SetResourceReference(StyleProperty, "SearchTextBox");
        System.Windows.Automation.AutomationProperties.SetName(field, title);
        var find = kind == ExeSearchKind.Text ? SearchIconButton("查找", "CodeSearchIconSearch") : SearchButton("查找");
        var previous = kind == ExeSearchKind.Text ? SearchIconButton("上一项", "CodeSearchIconArrowUp") : SearchButton("↑");
        previous.ToolTip = "上一项";
        System.Windows.Automation.AutomationProperties.SetName(previous, "上一项");
        previous.IsEnabled = false;
        var next = kind == ExeSearchKind.Text ? SearchIconButton("下一项", "CodeSearchIconArrowDown") : SearchButton("↓");
        next.ToolTip = "下一项";
        System.Windows.Automation.AutomationProperties.SetName(next, "下一项");
        next.IsEnabled = false;
        var cancel = SearchButton("取消搜索");
        cancel.IsEnabled = false;
        var open = SearchButton("跳转到匹配项");
        open.IsEnabled = false;
        var close = SearchButton("关闭");
        close.IsCancel = true;
        var scope = new ComboBox { ItemsSource = new[] { "整个 EXE", "仅可执行节" }, SelectedIndex = 0, MinWidth = 104 };
        scope.SetResourceReference(StyleProperty, "PreviewToolbarComboBox");
        var direction = new ComboBox { ItemsSource = new[] { "全部位置", "当前位置向下", "当前位置向上" }, SelectedIndex = 0, MinWidth = 124 };
        direction.SetResourceReference(StyleProperty, "PreviewToolbarComboBox");
        var matchCase = SearchToggle("FindMatchCaseGlyph", "区分大小写", field);
        var regex = SearchToggle("FindRegexGlyph", "使用正则表达式", field);
        var extras = new CheckBox { Content = "包括地址和位移", VerticalAlignment = VerticalAlignment.Center };
        var toolbar = new DockPanel();
        DockPanel.SetDock(next, Dock.Right);
        DockPanel.SetDock(previous, Dock.Right);
        toolbar.Children.Add(next);
        toolbar.Children.Add(previous);
        DockPanel.SetDock(find, Dock.Right);
        toolbar.Children.Add(find);
        if (kind == ExeSearchKind.Text)
        {
            var inputOptions = new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 2, 0)
            };
            inputOptions.Children.Add(matchCase);
            inputOptions.Children.Add(regex);
            App.SetSearchOptionsContent(field, inputOptions);
        }
        toolbar.Children.Add(field);
        var options = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        options.Children.Add(scope);
        options.Children.Add(direction);
        if (kind == ExeSearchKind.Value) options.Children.Add(extras);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
        var progress = new ProgressBar { Height = 3, Maximum = 1, Visibility = Visibility.Collapsed };
        var results = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow, HeadersVisibility = DataGridHeadersVisibility.Column,
            EnableRowVirtualization = true
        };
        var shown = new ObservableCollection<ExeSearchHit>();
        results.ItemsSource = shown;
        results.SetResourceReference(StyleProperty, "WorkspaceTableGrid");
        results.Columns.Add(new DataGridTextColumn { Header = "地址", Binding = new Binding(nameof(ExeSearchHit.Address)), Width = 125 });
        results.Columns.Add(new DataGridTextColumn { Header = "文件偏移", Binding = new Binding(nameof(ExeSearchHit.Offset)), Width = 100 });
        results.Columns.Add(new DataGridTextColumn { Header = "节", Binding = new Binding(nameof(ExeSearchHit.Section)), Width = 75 });
        results.Columns.Add(new DataGridTextColumn { Header = "匹配", Binding = new Binding(nameof(ExeSearchHit.Preview)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(open);
        buttons.Children.Add(cancel);
        buttons.Children.Add(close);
        var layout = new DockPanel { Margin = new Thickness(12) };
        foreach (var top in new FrameworkElement[] { toolbar, options, status, progress })
        {
            DockPanel.SetDock(top, Dock.Top);
            layout.Children.Add(top);
        }
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        layout.Children.Add(results);
        var window = new Window
        {
            Title = title, Owner = Window.GetWindow(this), Content = layout, Width = 780, Height = 470,
            MinWidth = 550, MinHeight = 280, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        window.SetResourceReference(StyleProperty, typeof(Window));
        CancellationTokenSource? request = null;
        ExeSearchHit? chosen = null;
        var startLocation = SelectedImageLocation();
        uint? startRva = startLocation?.Rva ?? CurrentAddress();
        var comments = kind == ExeSearchKind.Text ? GetFunctionComments()?.GetAssemblyComments() : null;
        var aliases = kind == ExeSearchKind.Text ? GetFunctionComments()?.GetSymbols() : null;
        find.Click += (_, _) => Start();
        cancel.Click += (_, _) => request?.Cancel();
        field.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter || !field.IsKeyboardFocused) return;
            args.Handled = true;
            Start();
        };
        results.SelectionChanged += (_, _) => UpdateResultActions();
        results.MouseDoubleClick += (_, args) => { if (ClickedRow(results, args)) Accept(); };
        results.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            Accept();
        };
        open.Click += (_, _) => Accept();
        previous.Click += (_, _) => MoveResult(-1);
        next.Click += (_, _) => MoveResult(1);
        window.Loaded += (_, _) => { field.Focus(); field.SelectAll(); };
        window.Closed += (_, _) => request?.Cancel();
        window.ShowDialog();
        if (chosen == null || !ReferenceEquals(current, index)) return;
        if (chosen.FileOffset is { } offset) OpenAtFileOffset(offset);
        else if (chosen.Rva is { } rva) OpenAtRva(rva);

        void Accept()
        {
            if (results.SelectedItem is not ExeSearchHit hit) return;
            chosen = hit;
            window.DialogResult = true;
        }

        void MoveResult(int step)
        {
            int position = results.SelectedIndex + step;
            if ((uint)position >= (uint)shown.Count) return;
            results.SelectedIndex = position;
            results.ScrollIntoView(shown[position]);
        }

        void AppendResults(IReadOnlyList<ExeSearchHit> snapshot)
        {
            for (int i = shown.Count; i < Math.Min(snapshot.Count, SearchResultLimit); i++) shown.Add(snapshot[i]);
            if (results.SelectedIndex < 0 && shown.Count > 0) results.SelectedIndex = 0;
            UpdateResultActions();
        }

        void UpdateResultActions()
        {
            open.IsEnabled = results.SelectedIndex >= 0;
            previous.IsEnabled = results.SelectedIndex > 0;
            next.IsEnabled = results.SelectedIndex + 1 < shown.Count;
        }

        async void Start()
        {
            string query = field.Text.Trim();
            if (query.Length == 0) return;
            request?.Cancel();
            var active = new CancellationTokenSource();
            request = active;
            var token = active.Token;
            var options = new ExeSearchOptions(kind, query, scope.SelectedIndex == 1,
                direction.SelectedIndex == 0 ? null : startRva, direction.SelectedIndex == 0 ? null : startLocation?.Offset,
                direction.SelectedIndex == 2,
                matchCase.IsChecked == true, regex.IsChecked == true, extras.IsChecked == true);
            exeSearchQueries[kind] = query;
            progress.Visibility = Visibility.Visible;
            progress.IsIndeterminate = true;
            cancel.IsEnabled = true;
            shown.Clear();
            UpdateResultActions();
            status.Text = "正在查找…";
            var updates = new Progress<double>(value =>
            {
                if (active != request || token.IsCancellationRequested) return;
                progress.IsIndeterminate = false;
                progress.Value = value;
                status.Text = $"正在查找 · {value:P0} · {shown.Count:N0} 条匹配";
            });
            var batches = new Progress<IReadOnlyList<ExeSearchHit>>(snapshot =>
            {
                if (active == request && !token.IsCancellationRequested) AppendResults(snapshot);
            });
            try
            {
                var found = await Task.Run(() => SearchExecutable(current, options, comments, aliases, updates, token, batches), token);
                if (token.IsCancellationRequested) return;
                AppendResults(found);
                status.Text = found.Count switch
                {
                    0 => "未找到匹配项。",
                    > SearchResultLimit => $"显示前 {SearchResultLimit:N0} 条匹配。",
                    _ => $"找到 {found.Count:N0} 条匹配。"
                };
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                if (active == request && window.IsVisible) status.Text = "已取消搜索。";
            }
            catch (RegexMatchTimeoutException) when (!token.IsCancellationRequested) { status.Text = "正则表达式匹配超时。"; }
            catch (Exception ex) when (!token.IsCancellationRequested) { status.Text = ex.Message; }
            finally
            {
                if (active == request)
                {
                    request = null;
                    cancel.IsEnabled = false;
                    progress.Visibility = Visibility.Collapsed;
                }
                active.Dispose();
            }
        }
    }

    private static Button SearchButton(string title)
    {
        var button = new Button { Content = title };
        button.SetResourceReference(StyleProperty, "PreviewToolbarButton");
        return button;
    }

    private static Button SearchIconButton(string title, string iconKey)
    {
        var button = new Button { ToolTip = title, Margin = new Thickness(0, 0, 2, 0) };
        button.SetResourceReference(StyleProperty, "CodeSearchIconButtonStyle");
        button.SetResourceReference(ContentControl.ContentProperty, iconKey);
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        return button;
    }

    private static ToggleButton SearchToggle(string iconKey, string description, TextBox input)
    {
        var button = new ToggleButton { ToolTip = description };
        button.SetResourceReference(StyleProperty, "SearchInputOptionToggle");
        button.SetResourceReference(ContentControl.ContentProperty, iconKey);
        System.Windows.Automation.AutomationProperties.SetName(button, description);
        button.Click += (_, _) =>
        {
            if (InputManager.Current.MostRecentInputDevice is MouseDevice) input.Focus();
        };
        return button;
    }
}
