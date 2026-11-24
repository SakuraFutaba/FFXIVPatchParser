using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public static class TreeStickyScroll
{
    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(TreeStickyScroll), new PropertyMetadata(false, OnEnabledChanged));
    private static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached("State", typeof(State), typeof(TreeStickyScroll));

    public static bool GetEnabled(DependencyObject control) => (bool)control.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject control, bool value) => control.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(DependencyObject control, DependencyPropertyChangedEventArgs e)
    {
        if (control is TreeView tree && (bool)e.NewValue && tree.GetValue(StateProperty) == null)
            tree.SetValue(StateProperty, new State(tree));
    }

    private sealed class State
    {
        private readonly record struct PinnedRow(TreeViewItem Item, IPathTreeRow Node, double Height, double VisibleHeight, double Left, double GuideLeft);

        private readonly TreeView tree;
        private StackPanel? layer;
        private bool queued;
        private List<PinnedRow> pinned = [];

        public State(TreeView tree)
        {
            this.tree = tree;
            tree.Loaded += (_, _) => Schedule();
            tree.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => Schedule()), true);
            tree.AddHandler(TreeViewItem.ExpandedEvent, new RoutedEventHandler((_, _) => Schedule()));
            tree.AddHandler(TreeViewItem.CollapsedEvent, new RoutedEventHandler((_, _) => Schedule()));
            tree.SizeChanged += (_, _) => Schedule();
            tree.IsVisibleChanged += (_, _) => Schedule();
            tree.ItemContainerGenerator.ItemsChanged += (_, _) => Schedule();
            Schedule();
        }

        private void Schedule()
        {
            if (queued || !tree.IsVisible) return;
            queued = true;
            _ = tree.Dispatcher.InvokeAsync(Update, DispatcherPriority.Loaded);
        }

        private void Update()
        {
            queued = false;
            var template = tree.Template;
            if (!tree.IsVisible || template?.FindName("PART_ScrollViewer", tree) is not ScrollViewer viewport ||
                viewport.Template?.FindName("PART_StickyFolders", viewport) is not StackPanel host) return;
            if (!ReferenceEquals(host, layer))
            {
                layer = host;
                pinned.Clear();
                layer.PreviewMouseWheel += (_, e) =>
                {
                    viewport.ScrollToVerticalOffset(viewport.VerticalOffset - e.Delta / 120.0 * 60);
                    e.Handled = true;
                };
            }

            var rows = new List<PinnedRow>();
            if (GetEnabled(tree) && viewport.VerticalOffset > 0)
            {
                double height = 0;
                TreeViewItem? parent = null;
                while (FindFirstRow(viewport, viewport, height) is { } item)
                {
                    var owner = ItemsControl.ItemsControlFromItemContainer(item) as TreeViewItem;
                    while (owner != parent && owner != null)
                    {
                        item = owner;
                        owner = ItemsControl.ItemsControlFromItemContainer(item) as TreeViewItem;
                    }
                    if (owner != parent) break;
                    if (item.Header is not IPathTreeRow { IsDirectory: true } node || !item.IsExpanded ||
                        Header(item) is not { } header ||
                        item.Template?.FindName("IndentGuide", item) is not Border guide) break;
                    var position = header.TranslatePoint(new Point(), viewport);
                    if (position.Y >= height || height + header.ActualHeight > viewport.ViewportHeight - header.ActualHeight)
                        break;
                    var bottom = item.TranslatePoint(new Point(0, item.ActualHeight), viewport).Y;
                    var visibleHeight = Math.Min(header.ActualHeight, bottom - height);
                    if (visibleHeight <= 0) break;
                    rows.Add(new(item, node, header.ActualHeight, visibleHeight, item.TranslatePoint(new Point(), host).X,
                        guide.TranslatePoint(new Point(), host).X));
                    height += visibleHeight;
                    parent = item;
                    if (visibleHeight < header.ActualHeight) break;
                }
            }

            if (pinned.SequenceEqual(rows)) return;
            pinned = rows;
            layer.Children.Clear();
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                var label = new TextBlock { Text = row.Node.Label, TextTrimming = TextTrimming.CharacterEllipsis };
                var button = new Button
                {
                    Content = label, Height = row.Height, Padding = new Thickness(row.Left, 0, 10, 0),
                    Margin = new Thickness(0), BorderThickness = new Thickness(0),
                    ToolTip = $"折叠 {row.Node.Label}"
                };
                button.SetResourceReference(FrameworkElement.StyleProperty, "StickyFolderButton");
                AutomationProperties.SetName(button, $"折叠 {row.Node.Label}");
                button.Click += (_, _) =>
                {
                    if (!ReferenceEquals(row.Item.Header, row.Node)) return;
                    row.Item.SetCurrentValue(TreeViewItem.IsExpandedProperty, false);
                    row.Item.BringIntoView(new Rect(0, 0, Math.Min(row.Item.ActualWidth, viewport.ViewportWidth), row.Height));
                    Schedule();
                };
                var container = new Grid { Height = row.Height, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, row.VisibleHeight - row.Height, 0, 0) };
                container.Children.Add(button);
                for (var ancestorIndex = 0; ancestorIndex < index; ancestorIndex++)
                {
                    var ancestor = rows[ancestorIndex];
                    var guide = new Border
                    {
                        HorizontalAlignment = HorizontalAlignment.Left,
                        RenderTransform = new TranslateTransform(ancestor.GuideLeft, 0)
                    };
                    guide.SetResourceReference(FrameworkElement.StyleProperty, "TreeIndentGuide");
                    container.Children.Add(guide);
                }
                var clip = new Grid { Height = row.VisibleHeight, ClipToBounds = true };
                clip.Children.Add(container);
                layer.Children.Add(clip);
            }
            layer.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static FrameworkElement? Header(TreeViewItem item) =>
            item.Template?.FindName("HeaderBorder", item) as FrameworkElement;

        private static TreeViewItem? FindFirstRow(DependencyObject root, ScrollViewer viewport, double y)
        {
            if (root is TreeViewItem item)
            {
                var top = item.TranslatePoint(new Point(), viewport).Y;
                if (top + item.ActualHeight <= y || top >= viewport.ViewportHeight) return null;
                if (Header(item) is { } header && header.TranslatePoint(new Point(0, header.ActualHeight), viewport).Y > y)
                    return item;
                if (!item.IsExpanded) return null;
            }

            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (FindFirstRow(VisualTreeHelper.GetChild(root, i), viewport, y) is { } row) return row;
            return null;
        }
    }
}
