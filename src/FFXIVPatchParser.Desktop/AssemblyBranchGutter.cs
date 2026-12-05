using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public sealed class AssemblyBranchGutter : FrameworkElement
{
    public const double GutterWidth = 54;
    private const int LaneCount = 7;
    private const int TargetPortCount = 3;
    private const double LaneSpacing = 5;
    private const double HitRadius = 3;
    private const double CrossingGap = 1.8;

    private readonly record struct Branch(int Source, int Target, int Lane, int Port)
    {
        public int First => Math.Min(Source, Target);
        public int Last => Math.Max(Source, Target);
    }

    private readonly record struct Route(Branch Branch, Point Source, Point Target);
    private readonly record struct HitLine(Branch Branch, Point From, Point To);

    private readonly Brush normalBrush = CreateBrush(Color.FromRgb(126, 144, 167));
    private readonly Brush selectedBrush = CreateBrush(Color.FromRgb(55, 108, 195));
    private readonly Brush hoverBrush = CreateBrush(Color.FromRgb(22, 87, 190));
    private readonly List<Branch>[] lanes = Enumerable.Range(0, LaneCount).Select(_ => new List<Branch>()).ToArray();
    private readonly Dictionary<int, Branch> bySource = [];
    private readonly Dictionary<int, int> targetPortCounts = [];
    private readonly List<HitLine> hitLines = [];
    private DataGrid? grid;
    private Rect hitBounds = Rect.Empty;
    private Point? pointer;
    private Branch? hovered;
    private bool redrawQueued;

    public AssemblyBranchGutter()
    {
        IsHitTestVisible = false;
        Focusable = false;
        Loaded += (_, _) => QueueRedraw();
        IsVisibleChanged += (_, _) =>
        {
            pointer = null;
            hovered = null;
            QueueRedraw();
        };
    }

    public bool IsPointerOverBranch => pointer is { } position && FindBranch(position) != null;

    public void Attach(DataGrid grid)
    {
        if (ReferenceEquals(this.grid, grid)) return;
        if (this.grid is { } old)
        {
            old.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(GridScrolled));
            old.LoadingRow -= RowsChanged;
            old.UnloadingRow -= RowsChanged;
            old.SelectionChanged -= SelectionChanged;
            old.SizeChanged -= GridResized;
            old.ColumnDisplayIndexChanged -= ColumnMoved;
            old.PreviewMouseMove -= PointerMoved;
            old.MouseLeave -= PointerLeft;
        }
        this.grid = grid;
        grid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(GridScrolled), true);
        grid.LoadingRow += RowsChanged;
        grid.UnloadingRow += RowsChanged;
        grid.SelectionChanged += SelectionChanged;
        grid.SizeChanged += GridResized;
        grid.ColumnDisplayIndexChanged += ColumnMoved;
        grid.PreviewMouseMove += PointerMoved;
        grid.MouseLeave += PointerLeft;
        QueueRedraw();
    }

    public void SetInstructions(IReadOnlyList<ClientFunctionInstruction>? instructions)
    {
        bySource.Clear();
        targetPortCounts.Clear();
        foreach (var lane in lanes) lane.Clear();
        hitLines.Clear();
        hovered = null;
        if (instructions is { Count: > 0 })
        {
            var indexes = new Dictionary<uint, int>(instructions.Count);
            for (int i = 0; i < instructions.Count; i++) indexes.Add(instructions[i].Rva, i);
            var branches = new List<Branch>();
            for (int source = 0; source < instructions.Count; source++)
            {
                var row = instructions[source];
                if (row.Flow is not ("ConditionalBranch" or "UnconditionalBranch") ||
                    row.TargetRva is not { } address || !indexes.TryGetValue(address, out var target)) continue;
                branches.Add(new(source, target, -1, -1));
            }

            foreach (var branch in branches.OrderBy(edge => edge.First).ThenBy(edge => edge.Last))
            {
                int port = targetPortCounts.GetValueOrDefault(branch.Target);
                int lane = port < TargetPortCount
                    ? Array.FindIndex(lanes, list => list.Count == 0 || list[^1].Last < branch.First)
                    : -1;
                if (lane < 0)
                {
                    bySource.Add(branch.Source, branch);
                    continue;
                }

                var placed = branch with { Lane = lane, Port = port };
                lanes[lane].Add(placed);
                targetPortCounts[branch.Target] = port + 1;
                bySource.Add(branch.Source, placed);
            }
        }
        QueueRedraw();
    }

    private void PointerMoved(object sender, MouseEventArgs e)
    {
        pointer = e.GetPosition(this);
        if (FindBranch(pointer.Value) != hovered) QueueRedraw();
    }

    private void PointerLeft(object sender, MouseEventArgs e)
    {
        pointer = null;
        if (hovered != null) QueueRedraw();
    }

    private Branch? FindBranch(Point position)
    {
        if (!hitBounds.Contains(position)) return null;
        var bestDistance = HitRadius * HitRadius;
        Branch? found = null;
        foreach (var line in hitLines)
        {
            if (position.X < Math.Min(line.From.X, line.To.X) - HitRadius ||
                position.X > Math.Max(line.From.X, line.To.X) + HitRadius ||
                position.Y < Math.Min(line.From.Y, line.To.Y) - HitRadius ||
                position.Y > Math.Max(line.From.Y, line.To.Y) + HitRadius) continue;
            var span = line.To - line.From;
            var progress = span.LengthSquared == 0 ? 0 : Math.Clamp(((position - line.From) * span) / span.LengthSquared, 0, 1);
            var distance = (position - (line.From + span * progress)).LengthSquared;
            if (distance > bestDistance || distance == bestDistance && line.Branch != hovered) continue;
            bestDistance = distance;
            found = line.Branch;
        }
        return found;
    }

    private void GridScrolled(object sender, ScrollChangedEventArgs e) => QueueRedraw();
    private void RowsChanged(object? sender, DataGridRowEventArgs e) => QueueRedraw();
    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => QueueRedraw();
    private void GridResized(object sender, SizeChangedEventArgs e) => QueueRedraw();
    private void ColumnMoved(object? sender, DataGridColumnEventArgs e) => QueueRedraw();

    private void QueueRedraw()
    {
        if (redrawQueued || !IsVisible) return;
        redrawQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            redrawQueued = false;
            InvalidateVisual();
        });
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        hitLines.Clear();
        hitBounds = Rect.Empty;
        if (grid is not { IsVisible: true, Columns.Count: > 0 } || bySource.Count == 0 ||
            FindChild<ScrollContentPresenter>(grid) is not { ActualHeight: > 0 } viewport) return;
        var clip = new Rect(viewport.TranslatePoint(default, this), viewport.RenderSize);
        var rows = new Dictionary<int, (double Top, double Height)>();
        double? columnLeft = null;
        CollectRows(viewport);
        if (columnLeft is not { } left || rows.Count == 0) return;
        clip.Intersect(new Rect(left, clip.Top, Math.Min(grid.Columns[0].ActualWidth, GutterWidth), clip.Height));
        if (clip.IsEmpty) return;
        hitBounds = clip;

        var dpi = VisualTreeHelper.GetDpi(this);
        var origin = PresentationSource.FromVisual(this) != null ? PointToScreen(default) : default;
        var normalPens = CreatePens(normalBrush, 1);
        var selectedPens = CreatePens(selectedBrush, 1);
        var hoverPens = CreatePens(hoverBrush, 2);
        double step = Math.Round(LaneSpacing * dpi.DpiScaleX) / dpi.DpiScaleX;
        int first = rows.Keys.Min(), last = rows.Keys.Max();
        var routes = new List<Route>();
        foreach (var lane in lanes)
        {
            int lo = 0, hi = lane.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (lane[mid].Last < first) lo = mid + 1;
                else hi = mid;
            }
            for (int i = lo; i < lane.Count && lane[i].First <= last; i++)
                routes.Add(CreateRoute(lane[i]));
        }

        var stubs = new List<Branch>();
        foreach (int row in rows.Keys)
            if (bySource.TryGetValue(row, out var branch) && branch.Lane < 0)
                stubs.Add(branch);

        // 轨道满或目标行空间不足时，源行保留短标记。悬停或选中源行后沿预留通道显示完整连线。
        Branch? selectedOverflow = bySource.TryGetValue(grid.SelectedIndex, out var selected) && selected.Lane < 0 ? selected : null;
        var previousOverflow = hovered is { Lane: < 0 } previous ? previous : selectedOverflow;
        AddOverflow(previousOverflow);
        RecordHitLines();
        hovered = pointer is { } position ? FindBranch(position) : null;
        var activeOverflow = hovered is { Lane: < 0 } overflow ? overflow : selectedOverflow;
        if (activeOverflow != previousOverflow)
        {
            if (routes.Count > 0 && routes[^1].Branch.Lane < 0) routes.RemoveAt(routes.Count - 1);
            AddOverflow(activeOverflow);
            RecordHitLines();
        }

        drawing.PushClip(new RectangleGeometry(clip));
        foreach (var route in routes.Where(route => route.Branch != hovered)) DrawRoute(route, false);
        if (hovered is { } hot && hot.First <= last && first <= hot.Last) DrawRoute(CreateRoute(hot), true);
        foreach (var stub in stubs.Where(branch => branch != activeOverflow))
            Stroke(new Point(Tip() - 5, SourceY(stub)), new Point(Tip(), SourceY(stub)), normalBrush, false);
        drawing.Pop();

        double PixelX(double x) => PixelCenter(x, origin.X, dpi.DpiScaleX);
        double PixelY(double y) => PixelCenter(y, origin.Y, dpi.DpiScaleY);
        double Tip() => PixelX(left + GutterWidth - 4);
        double Y(int row, double fraction) => rows.TryGetValue(row, out var bounds)
            ? PixelY(bounds.Top + bounds.Height * fraction) : row < first ? clip.Top - 4 : clip.Bottom + 4;
        double SourceY(Branch edge) => Y(edge.Source, targetPortCounts.ContainsKey(edge.Source) || edge.Source == edge.Target ? .16 : .5);
        (Pen Vertical, Pen Horizontal) CreatePens(Brush brush, int pixels) =>
            (new(brush, pixels / dpi.DpiScaleX), new(brush, pixels / dpi.DpiScaleY));

        void AddOverflow(Branch? branch)
        {
            if (branch is { } edge && edge.First <= last && first <= edge.Last) routes.Add(CreateRoute(edge));
        }

        Route CreateRoute(Branch edge)
        {
            double x = PixelX(left + GutterWidth - 13) - (edge.Lane < 0 ? LaneCount : edge.Lane) * step;
            int count = targetPortCounts.GetValueOrDefault(edge.Target);
            double targetFraction = edge.Port < 0 ? .86
                : (bySource.ContainsKey(edge.Target) ? .55 : .5) + (edge.Port - (count - 1) / 2d) * .18;
            return new(edge, new(x, SourceY(edge)), new(x, Y(edge.Target, targetFraction)));
        }

        void RecordHitLines()
        {
            hitLines.Clear();
            foreach (var route in routes)
            {
                hitLines.Add(new(route.Branch, route.Source, route.Target));
                if (rows.ContainsKey(route.Branch.Source))
                    hitLines.AddRange(ArmSections(route.Branch, route.Source));
                if (rows.ContainsKey(route.Branch.Target))
                    hitLines.AddRange(ArmSections(route.Branch, route.Target));
            }
            foreach (var stub in stubs)
                hitLines.Add(new(stub, new(Tip() - 5, SourceY(stub)), new(Tip(), SourceY(stub))));
        }

        IEnumerable<HitLine> ArmSections(Branch branch, Point start)
        {
            // 横线在穿越另一条轨道时留空，避免交叉点看成合流节点。
            var crossings = routes.Where(other => other.Branch != branch && other.Source.X > start.X &&
                    start.Y >= Math.Min(other.Source.Y, other.Target.Y) && start.Y <= Math.Max(other.Source.Y, other.Target.Y))
                .Select(other => other.Source.X).Order();
            double x = start.X;
            foreach (double crossing in crossings)
            {
                double stop = crossing - CrossingGap;
                if (stop > x) yield return new(branch, new(x, start.Y), new(stop, start.Y));
                x = crossing + CrossingGap;
            }
            if (Tip() > x) yield return new(branch, new(x, start.Y), new(Tip(), start.Y));
        }

        void DrawRoute(Route route, bool active)
        {
            var brush = active ? hoverBrush
                : route.Branch.Source == grid.SelectedIndex || route.Branch.Target == grid.SelectedIndex ? selectedBrush : normalBrush;
            Stroke(route.Source, route.Target, brush, active);
            if (rows.ContainsKey(route.Branch.Source)) DrawArm(route.Source, false);
            if (rows.ContainsKey(route.Branch.Target)) DrawArm(route.Target, true);

            void DrawArm(Point start, bool incoming)
            {
                double tip = Tip();
                foreach (var line in ArmSections(route.Branch, start)) Stroke(line.From, line.To, brush, active);
                if (!incoming) return;
                double h = active ? 2.4 : 1.7;
                var head = new StreamGeometry();
                using (var path = head.Open())
                {
                    path.BeginFigure(new(tip - (active ? 5 : 4), start.Y - h), true, true);
                    path.LineTo(new(tip, start.Y), true, false);
                    path.LineTo(new(tip - (active ? 5 : 4), start.Y + h), true, false);
                }
                drawing.DrawGeometry(brush, null, head);
            }
        }

        void Stroke(Point from, Point to, Brush brush, bool active)
        {
            bool vertical = from.X == to.X;
            double scale = vertical ? dpi.DpiScaleX : dpi.DpiScaleY;
            if (active)
            {
                var move = vertical ? new Vector(-.5 / scale, 0) : new Vector(0, -.5 / scale);
                from += move;
                to += move;
            }
            var pens = active ? hoverPens : brush == selectedBrush ? selectedPens : normalPens;
            drawing.DrawLine(vertical ? pens.Vertical : pens.Horizontal, from, to);
        }

        void CollectRows(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is not DataGridRow row) { CollectRows(child); continue; }
                int index = row.GetIndex();
                if (index < 0 || !row.IsVisible || row.ActualHeight <= 0) continue;
                var top = row.TranslatePoint(default, this).Y;
                if (top >= clip.Bottom || top + row.ActualHeight <= clip.Top) continue;
                rows[index] = (top, row.ActualHeight);
                if (!columnLeft.HasValue)
                {
                    DependencyObject? content = grid.Columns[0].GetCellContent(row);
                    while (content != null && content != row && content is not DataGridCell)
                        content = VisualTreeHelper.GetParent(content);
                    if (content is DataGridCell cell) columnLeft = cell.TranslatePoint(default, this).X;
                }
            }
        }
    }

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindChild<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private static double PixelCenter(double position, double origin, double scale) =>
        (Math.Floor(position * scale + origin) + 0.5 - origin) / scale;

    private static Brush CreateBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
