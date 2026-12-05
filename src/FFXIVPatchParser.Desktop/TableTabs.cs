using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

internal static class TableTabs
{
    public static void Render(Panel panel, IEnumerable<string> names, string? current, string? preview,
        Action<string> select, Action<string> pin, Action<string> close, Func<string, string>? title = null,
        Action<string, string, bool>? move = null, bool startsAtEditorEdge = true)
    {
        panel.Children.Clear();
        var previousIsInactive = false;
        foreach (var name in names)
        {
            var label = title?.Invoke(name) ?? name;
            var content = new Grid();
            var tab = new Button
            {
                Content = new TextBlock { Text = label, MaxWidth = 250, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = name == preview ? $"{name} · 预览，双击固定" : name
            };
            tab.SetResourceReference(FrameworkElement.StyleProperty, "EditorTabButton");
            System.Windows.Automation.AutomationProperties.SetName(tab, label);
            if (name == preview)
            {
                if (label.All(character => character <= '\u024f')) tab.FontStyle = FontStyles.Italic;
                tab.PreviewMouseDoubleClick += (_, e) => { e.Handled = true; pin(name); };
            }
            tab.Click += (_, _) => select(name);
            content.Children.Add(tab);
            var dismiss = new Button { Content = "×", ToolTip = $"关闭 {label} (Ctrl+F4)" };
            dismiss.SetResourceReference(FrameworkElement.StyleProperty, "EditorTabCloseButton");
            System.Windows.Automation.AutomationProperties.SetName(dismiss, "关闭 " + label);
            dismiss.Click += (_, _) => close(name);
            content.Children.Add(dismiss);
            var active = name == current;
            var border = new WorkspaceEditorTabSurface
            {
                Child = content, Tag = active ? "active" : null,
                IsFirst = startsAtEditorEdge && panel.Children.Count == 0, StartsWithDivider = previousIsInactive && !active
            };
            previousIsInactive = !active;
            border.SetResourceReference(FrameworkElement.StyleProperty, "EditorTabSurface");
            var menu = new ContextMenu();
            var keep = new MenuItem { Header = "固定标签", IsEnabled = name == preview };
            keep.Click += (_, _) => pin(name);
            var closeItem = new MenuItem { Header = "关闭标签", InputGestureText = "Ctrl+F4" };
            closeItem.Click += (_, _) => close(name);
            menu.Items.Add(keep);
            menu.Items.Add(closeItem);
            border.ContextMenu = menu;
            border.PreviewMouseDown += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Middle) return;
                e.Handled = true;
                close(name);
            };
            if (move != null) BindDrag(panel, border, tab, name, move);
            panel.Children.Add(border);
            if (name == current) border.Loaded += (_, _) => border.BringIntoView();
        }
    }

    private static (Panel Host, string Key)? dragged;

    private static void BindDrag(Panel host, Border surface, Button label, string name, Action<string, string, bool> move)
    {
        Point? start = null;
        label.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(host);
        label.PreviewMouseLeftButtonUp += (_, _) => start = null;
        label.PreviewMouseMove += (_, e) =>
        {
            if (start is not { } point || e.LeftButton != MouseButtonState.Pressed || host.Children.Count < 2) return;
            var delta = e.GetPosition(host) - point;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null;
            e.Handled = true;
            dragged = (host, name);
            try { DragDrop.DoDragDrop(label, new DataObject("FFXIVPatchParser.EditorTab", ""), DragDropEffects.Move); }
            finally { dragged = null; }
        };

        DropIndicator? hint = null;
        surface.AllowDrop = true;
        surface.PreviewDragOver += (_, e) =>
        {
            if (dragged is not { } source || source.Host != host || source.Key == name) return;
            var after = e.GetPosition(surface).X >= surface.ActualWidth / 2;
            if (hint?.After != after && AdornerLayer.GetAdornerLayer(surface) is { } layer)
            {
                ClearDropHint();
                hint = new DropIndicator(surface, after) { IsHitTestVisible = false };
                layer.Add(hint);
            }
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        };
        surface.PreviewDragLeave += (_, _) => ClearDropHint();
        surface.PreviewDrop += (_, e) =>
        {
            ClearDropHint();
            if (dragged is not { } source || source.Host != host || source.Key == name) return;
            e.Handled = true;
            move(source.Key, name, e.GetPosition(surface).X >= surface.ActualWidth / 2);
        };

        void ClearDropHint()
        {
            if (hint != null && VisualTreeHelper.GetParent(hint) is AdornerLayer layer) layer.Remove(hint);
            hint = null;
        }
    }

    private sealed class DropIndicator(Border surface, bool after) : Adorner(surface)
    {
        public bool After { get; } = after;
        protected override void OnRender(DrawingContext context)
        {
            var x = After ? Math.Max(0, surface.ActualWidth - 2) : 0;
            context.DrawRectangle((Brush)surface.FindResource("Accent"), null, new Rect(x, 0, 2, surface.ActualHeight));
        }
    }

    public static Action CaptureFilteredCell<TRow, TKey>(DataGrid grid, Func<TRow, TKey> key) where TRow : class
    {
        var current = grid.CurrentCell;
        if (grid.SelectedCells.Count == 0) return () => { };
        if (!current.IsValid || !grid.SelectedCells.Contains(current)) current = grid.SelectedCells[0];
        if (current.Item is not TRow selected || current.Column is not { } column) return () => { };
        var rowKey = key(selected);
        var index = grid.Columns.IndexOf(column);
        var path = column.SortMemberPath;
        return () =>
        {
            var targetColumn = string.IsNullOrEmpty(path) ? grid.Columns.ElementAtOrDefault(index)
                : grid.Columns.FirstOrDefault(candidate => candidate.SortMemberPath == path);
            if (targetColumn == null) return;
            var row = grid.Items.OfType<TRow>().FirstOrDefault(item => EqualityComparer<TKey>.Default.Equals(key(item), rowKey));
            if (row == null) return;
            var cell = new DataGridCellInfo(row, targetColumn);
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            grid.ScrollIntoView(row, targetColumn);
        };
    }

    public static Action Capture(DataGrid grid)
    {
        var restore = TableColumnSizing.Capture(grid, true);
        var index = grid.Items.IndexOf(grid.CurrentCell.Item);
        var column = grid.CurrentCell.Column?.DisplayIndex ?? -1;
        return () =>
        {
            if (index >= 0 && index < grid.Items.Count && column >= 0 && column < grid.Columns.Count)
            {
                var cell = new DataGridCellInfo(grid.Items[index], grid.Columns[column]);
                grid.CurrentCell = cell;
                grid.SelectedCells.Clear();
                grid.SelectedCells.Add(cell);
            }
            restore();
        };
    }

    public static void CopyName(object sender, MouseButtonEventArgs e)
    {
        // 阻止 TreeViewItem 的右键选择，只对点击的叶子显示菜单。
        e.Handled = true;
        var element = e.OriginalSource as DependencyObject;
        while (element != null && element is not TreeViewItem)
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        if (element is not TreeViewItem { DataContext: PathTreeNode { IsDirectory: false } node } item) return;
        var name = node.Payload switch { string text => text, SheetChange sheet => sheet.Name, _ => null };
        if (name == null) return;
        var menu = new ContextMenu { PlacementTarget = item };
        var copy = new MenuItem
        {
            Header = "复制表名",
            Icon = new ContentControl { Content = "复制", ContentTemplate = (DataTemplate)Application.Current.FindResource("CopyIcon"), Focusable = false }
        };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(name); }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                MessageBox.Show("剪贴板正被其他程序占用，请再试一次。", "复制表名", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        };
        menu.Items.Add(copy);
        menu.IsOpen = true;
    }
}

internal sealed class TableTabCollection<T> where T : class
{
    private readonly OrderedDictionary<string, T?> tabs = new(StringComparer.OrdinalIgnoreCase);
    private string? opening;
    private (string Name, bool Pin)? pending;

    public string? Preview { get; private set; }
    public string? Opening => opening;
    public int Count => tabs.Count;
    public IEnumerable<string> Names => tabs.Keys;
    public T? this[string name] { set => tabs[name] = value; }
    public bool Contains(string name) => tabs.ContainsKey(name);
    public T? State(string name) => tabs.GetValueOrDefault(name);

    public void Open(string name)
    {
        if (tabs.ContainsKey(name)) return;
        var index = Preview == null ? tabs.Count : tabs.IndexOf(Preview);
        if (Preview != null) tabs.RemoveAt(index);
        tabs.Insert(index, name, null);
        Preview = name;
    }

    public void RestorePinned(string name, int index, T? state)
    {
        if (!tabs.ContainsKey(name)) tabs.Insert(Math.Clamp(index, 0, tabs.Count), name, state);
    }

    public bool Pin(string name)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(Preview, name)) return false;
        Preview = null;
        return true;
    }

    public bool Move(string name, string target, bool after)
    {
        var from = tabs.IndexOf(name);
        var to = tabs.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return false;
        if (after) to++;
        if (from < to) to--;
        if (from == to) return false;
        var state = tabs[name];
        tabs.RemoveAt(from);
        tabs.Insert(to, name, state);
        return true;
    }

    public int Close(string name)
    {
        var index = tabs.IndexOf(name);
        if (index < 0) return index;
        Pin(name);
        tabs.RemoveAt(index);
        return index;
    }

    public void Clear()
    {
        tabs.Clear();
        Preview = null;
        pending = null;
    }

    // 读取表格时目录仍可点击。固定当前表立即生效，切表使用最近一次请求。
    public async Task OpenFromTreeAsync(string name, bool pin, Func<string, bool, Task> open)
    {
        if (opening != null)
        {
            if (opening == name)
            {
                pending = null;
                if (pin) await open(name, true);
            }
            else
            {
                pending = (name, pin || (pending is { Pin: true } next && next.Name == name));
            }
            return;
        }

        (string Name, bool Pin)? request = (name, pin);
        try
        {
            while (request is { } next)
            {
                pending = null;
                opening = next.Name;
                await open(next.Name, next.Pin);
                request = pending;
            }
        }
        finally { opening = null; }
    }
}
