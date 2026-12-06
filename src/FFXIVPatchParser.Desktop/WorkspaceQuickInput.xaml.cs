using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

internal sealed record QuickMatch(string Label, string Detail, Func<Task> OpenAsync)
{
    public bool Recent { get; init; }
    public string Location => string.IsNullOrEmpty(Detail) ? Label : Detail;
    public QuickMatch(string label, string detail, Action open)
        : this(label, detail, () => { open(); return Task.CompletedTask; }) { }
}
internal delegate IEnumerable<QuickMatch> QuickSearch(string query, CancellationToken token);
internal sealed record QuickScope(FrameworkElement Owner, string Name, TextBox? Filter, Func<QuickSearch>? Source,
    Func<string, bool>? AcceptPath = null, Func<string, Task>? OpenPath = null)
{
    public Panel? FilterOptions { get; init; }
}

public partial class WorkspaceQuickInput : UserControl
{
    private static readonly DependencyPropertyKey IsFilterOpenPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsFilterOpen), typeof(bool), typeof(WorkspaceQuickInput), new PropertyMetadata(false));

    public static readonly DependencyProperty IsFilterOpenProperty = IsFilterOpenPropertyKey.DependencyProperty;
    public bool IsFilterOpen => (bool)GetValue(IsFilterOpenProperty);

    private QuickScope? scope;
    private bool finding;
    private CancellationTokenSource? request;
    private Task searchTask = Task.CompletedTask;
    private IInputElement? previousFocus;
    private Window? window;
    private Button? filterButton;

    public WorkspaceQuickInput() => InitializeComponent();

    internal FrameworkElement? Owner => scope?.Owner;

    internal void Show(QuickScope next, bool find, Button? button = null)
    {
        if (scope == null)
        {
            previousFocus = Keyboard.FocusedElement;
            window = Window.GetWindow(this);
            if (window != null)
            {
                window.PreviewMouseDown += OutsideClick;
                window.Deactivated += WindowDeactivated;
            }
        }
        request?.Cancel();
        scope = null;
        Query.ClearValue(TextBox.TextProperty);
        finding = find;
        filterButton = find ? button : null;
        scope = next;
        Query.Tag = find ? next.Filter?.Tag ?? $"筛选{next.Name}…" : $"快速打开{next.Name} · 输入名称或路径…";
        AutomationProperties.SetName(Query, (string)Query.Tag);
        ExtraFilters.Content = find ? next.FilterOptions : null;
        Results.Visibility = find ? Visibility.Collapsed : Visibility.Visible;
        Results.ItemsSource = null;
        if (find)
        {
            Query.SetBinding(TextBox.TextProperty, new Binding(nameof(TextBox.Text))
            {
                Source = next.Filter, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            });
            Feedback.Visibility = Visibility.Collapsed;
        }
        else searchTask = RefreshResultsAsync();
        Visibility = Visibility.Visible;
        SetValue(IsFilterOpenPropertyKey, finding);
        UpdateLayout();
        Query.Focus();
        Query.SelectAll();
    }

    internal void Dismiss(bool restoreFocus = false)
    {
        if (scope == null) return;
        scope = null;
        filterButton = null;
        SetValue(IsFilterOpenPropertyKey, false);
        request?.Cancel();
        if (window != null)
        {
            window.PreviewMouseDown -= OutsideClick;
            window.Deactivated -= WindowDeactivated;
            window = null;
        }
        Query.ClearValue(TextBox.TextProperty);
        foreach (var combo in FilterMenus()) combo.IsDropDownOpen = false;
        ExtraFilters.Content = null;
        Results.ItemsSource = null;
        Visibility = Visibility.Collapsed;
        if (restoreFocus && previousFocus is UIElement { IsVisible: true, IsEnabled: true } previous)
            previous.Focus();
        previousFocus = null;
    }

    private void WindowDeactivated(object? sender, EventArgs e) => Dismiss();

    private void OutsideClick(object sender, MouseButtonEventArgs e)
    {
        // 让漏斗的 Click 收起当前筛选，避免按下时先关闭、松开时又打开。
        if (e.ChangedButton == MouseButton.Left && filterButton is { IsVisible: true, IsEnabled: true } button &&
            new Rect(button.RenderSize).Contains(e.GetPosition(button)))
        {
            // 下拉菜单捕获鼠标时，漏斗不会收到 Click。
            if (Mouse.Captured is ComboBox { IsDropDownOpen: true } combo && FilterMenus().Contains(combo))
            {
                e.Handled = true;
                Dismiss();
            }
            return;
        }
        if (new Rect(RenderSize).Contains(e.GetPosition(this))) return;
        if (FilterMenuOpen() && e.OriginalSource is Visual source &&
            PresentationSource.FromVisual(source) != PresentationSource.FromVisual(this)) return;
        Dismiss();
    }

    private IEnumerable<ComboBox> FilterMenus() => ExtraFilters.Content is Panel options ? options.Children.OfType<ComboBox>() : [];

    private bool FilterMenuOpen() => FilterMenus().Any(combo => combo.IsDropDownOpen);

    private void CloseClicked(object sender, RoutedEventArgs e) => Dismiss(true);

    private void QueryChanged(object sender, TextChangedEventArgs e)
    {
        if (scope != null && !finding) searchTask = RefreshResultsAsync();
    }

    private async Task RefreshResultsAsync()
    {
        request?.Cancel();
        if (scope?.Source == null) return;
        using var current = new CancellationTokenSource();
        var token = current.Token;
        request = current;
        var query = Query.Text.Trim().Replace('\\', '/');
        Results.ItemsSource = null;
        Feedback.Text = "正在查找…";
        Feedback.Visibility = Visibility.Visible;
        try
        {
            if (query.Length != 0) await Task.Delay(85, token);
            var search = scope.Source();
            var matches = await Task.Run(() => search(query, token).Take(40).ToList(), token);
            token.ThrowIfCancellationRequested();
            var exact = matches.FindIndex(item => query.Equals(item.Location, StringComparison.OrdinalIgnoreCase) ||
                query.Equals(item.Label, StringComparison.OrdinalIgnoreCase));
            if (exact > 0)
            {
                var match = matches[exact];
                matches.RemoveAt(exact);
                matches.Insert(0, match);
            }
            if (exact < 0 && scope.OpenPath is { } open && scope.AcceptPath?.Invoke(query) == true)
            {
                var explicitPath = query.Contains('/') || query.StartsWith("sqpack:", StringComparison.OrdinalIgnoreCase);
                matches.Insert(explicitPath ? 0 : matches.Count, new("打开输入的路径", query, () => open(query)));
            }
            Results.ItemsSource = matches;
            Results.SelectedIndex = matches.Count > 0 ? 0 : -1;
            Feedback.Text = matches.Count == 0 ? $"当前{scope.Name}目录中没有匹配项" : "";
            Feedback.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) Feedback.Text = "读取目录失败 · " + ex.Message;
        }
        finally { if (request == current) request = null; }
    }

    private async void InputKeyDown(object sender, KeyEventArgs e)
    {
        if (scope == null || Keyboard.Modifiers != ModifierKeys.None) return;
        if (finding && (FilterMenuOpen() || e.Key == Key.Enter && !Query.IsKeyboardFocusWithin)) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss(true);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (finding) Dismiss(true);
            else
            {
                var pending = searchTask;
                await pending;
                if (scope != null && !finding && pending == searchTask && Results.SelectedItem is QuickMatch match)
                    await OpenAsync(match);
            }
        }
        else if (!finding && e.Key is Key.Down or Key.Up && Results.Items.Count > 0)
        {
            e.Handled = true;
            Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Results.Items.Count - 1);
            Results.ScrollIntoView(Results.SelectedItem);
            Query.Focus();
        }
    }

    private async void ResultClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject origin &&
            ItemsControl.ContainerFromElement(Results, origin) is ListBoxItem { Content: QuickMatch match })
            await OpenAsync(match);
    }

    private async Task OpenAsync(QuickMatch match)
    {
        Dismiss(true);
        try { await match.OpenAsync(); }
        catch (Exception ex) { MainWindow.Notify(this, "打开资源失败 · " + ex.Message); }
    }
}
