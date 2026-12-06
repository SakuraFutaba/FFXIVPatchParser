using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public sealed class AssemblyBranchGutter : FrameworkElement
{
    public const int LaneCount = 10;
    private const double LaneSpacing = 4;
    private const double SparseLaneSpacing = 12;
    public const double GutterWidth = 18 + (LaneCount - 1) * LaneSpacing;
    public const double AddressInset = GutterWidth + 2;
    public const double MinimumAddressWidth = AddressInset + 18;
    public static Thickness AddressMargin { get; } = new(AddressInset, 0, 0, 0);
    public static Thickness AddressHeaderPadding { get; } = new(AddressInset + 5, 0, 5, 0);

    internal readonly record struct Edge(int Source, int Target, bool Conditional, bool Remote = false);

    private sealed record Branch(int Target, Edge[] Edges, int First, int Last, int Lane);
    private sealed record Route(Branch Branch, double X, double Top, double Bottom, double? SolidTop, double? SolidBottom);
    private readonly record struct HitLine(int Target, Point From, Point To);
    private readonly record struct Stroke(HitLine Line, bool Dashed);
    private readonly record struct ArrowHead(int Target, Point Tip, bool? Up);

    private static readonly Brush NormalBrush = CreateBrush(Color.FromRgb(126, 144, 167));
    private static readonly Brush SelectedBrush = CreateBrush(Color.FromRgb(55, 108, 195));
    private static readonly Brush HoverBrush = CreateBrush(Color.FromRgb(22, 87, 190));
    private readonly List<HitLine> hitLines = [];
    private readonly List<Stroke> strokes = [];
    private readonly List<ArrowHead> heads = [];
    private readonly DrawingVisual branchDrawing = new();
    private readonly DrawingVisual hoverDrawing = new();
    private Geometry? sceneClip;
    private DpiScale sceneDpi;
    private DataGrid? grid;
    private Func<int, int, IReadOnlyList<Edge>>? imageEdges;
    private (int First, int Last)? imageRange;
    private (int First, int Last, int Selected)? arrangedRange;
    private IReadOnlyList<Edge> viewportEdges = [];
    private Branch[] branches = [];
    private Edge[] markers = [];
    private Rect hitBounds = Rect.Empty;
    private Point? pointer;
    private int? hoveredTarget;
    private int? selectedTarget;
    private bool redrawQueued;

    public AssemblyBranchGutter()
    {
        IsHitTestVisible = false;
        Focusable = false;
        AddVisualChild(branchDrawing);
        AddVisualChild(hoverDrawing);
        Loaded += (_, _) => QueueRedraw();
        IsVisibleChanged += (_, _) =>
        {
            pointer = null;
            UpdateHover(null);
            QueueRedraw();
        };
    }

    protected override int VisualChildrenCount => 2;

    protected override Visual GetVisualChild(int index) => index switch
    {
        0 => branchDrawing,
        1 => hoverDrawing,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    public bool IsPointerOverBranch => hoveredTarget.HasValue;

    internal bool ContainsGutter(Point position) => hitBounds.Contains(position);

    internal bool TrySelectArrow(Point position)
    {
        int? target = FindTarget(position);
        SelectArrow(target);
        return target.HasValue;
    }

    private void SelectArrow(int? target)
    {
        if (selectedTarget == target) return;
        selectedTarget = target;
        QueueRedraw();
    }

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
            old.PreviewMouseMove -= PointerMoved;
            old.MouseLeave -= PointerLeft;
        }
        this.grid = grid;
        grid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(GridScrolled), true);
        grid.LoadingRow += RowsChanged;
        grid.UnloadingRow += RowsChanged;
        grid.SelectionChanged += SelectionChanged;
        grid.SizeChanged += GridResized;
        grid.PreviewMouseMove += PointerMoved;
        grid.MouseLeave += PointerLeft;
        QueueRedraw();
    }

    internal void SetImageSource(Func<int, int, IReadOnlyList<Edge>>? getEdges)
    {
        imageEdges = getEdges;
        imageRange = null;
        viewportEdges = [];
        arrangedRange = null;
        selectedTarget = null;
        QueueRedraw();
    }

    public void SetInstructions(IReadOnlyList<ClientFunctionInstruction>? instructions, Func<uint, int>? rowIndex = null)
    {
        if (imageEdges != null) return;
        var edges = new List<Edge>();
        if (instructions is { Count: > 0 })
        {
            var indexes = new Dictionary<uint, int>(instructions.Count);
            for (int i = 0; i < instructions.Count; i++) indexes[instructions[i].Rva] = rowIndex?.Invoke(instructions[i].Rva) ?? i;
            foreach (var instruction in instructions)
            {
                int start = indexes[instruction.Rva];
                if (instruction.Flow is not ("ConditionalBranch" or "UnconditionalBranch") ||
                    instruction.TargetRva is not uint target || !indexes.TryGetValue(target, out int end) || end < 0 ||
                    start < 0) continue;
                edges.Add(new(start, end, instruction.Flow == "ConditionalBranch"));
            }
        }
        viewportEdges = edges;
        arrangedRange = null;
        QueueRedraw();
    }

    private void ArrangeBranches(int first, int last, int selected)
    {
        var lanes = Enumerable.Range(0, LaneCount).Select(_ => new List<Branch>()).ToArray();
        var result = new List<Branch>();
        var remote = viewportEdges.Where(edge => edge.Remote && IsVisible(edge.Source)).ToList();
        var groups = viewportEdges.Where(edge => !edge.Remote).Distinct().GroupBy(edge => edge.Target)
            .Select(group => new Branch(group.Key, group.OrderBy(edge => edge.Source).ToArray(),
                Math.Min(group.Key, group.Min(edge => edge.Source)), Math.Max(group.Key, group.Max(edge => edge.Source)), -1))
            .Where(branch => branch.First <= last && branch.Last >= first)
            .OrderBy(Priority)
            .ThenBy(branch => branch.Last - branch.First).ThenBy(branch => branch.Target);
        foreach (var branch in groups)
        {
            int lane = Array.FindIndex(lanes, occupied => !occupied.Exists(other =>
                other.Last >= branch.First && other.First <= branch.Last));
            if (lane < 0)
            {
                remote.AddRange(branch.Edges.Where(edge => IsVisible(edge.Source)));
                continue;
            }
            lanes[lane].Add(branch);
            result.Add(branch with { Lane = lane });
        }
        branches = result.ToArray();
        markers = remote.ToArray();

        bool IsVisible(int row) => row >= first && row <= last;

        int Priority(Branch branch)
        {
            if (IsVisible(selected) && (selected == branch.Target || branch.Edges.Any(edge => edge.Source == selected))) return 1;
            bool targetVisible = IsVisible(branch.Target);
            bool sourceVisible = branch.Edges.Any(edge => IsVisible(edge.Source));
            return targetVisible && sourceVisible ? 2 : targetVisible || sourceVisible ? 3 : 4;
        }
    }

    private void PointerMoved(object sender, MouseEventArgs e)
    {
        pointer = e.GetPosition(this);
        UpdateHover(FindTarget(pointer.Value));
    }

    private void PointerLeft(object sender, MouseEventArgs e)
    {
        pointer = null;
        UpdateHover(null);
    }

    private void UpdateHover(int? target, bool repaint = false)
    {
        if (!repaint && target == hoveredTarget) return;
        hoveredTarget = target;
        using var drawing = hoverDrawing.RenderOpen();
        if (target is not int address || sceneClip == null) return;
        drawing.PushClip(sceneClip);
        DrawStrokes(drawing, strokes.Where(stroke => stroke.Line.Target == address), _ => HoverBrush, sceneDpi, highlight: true);
        foreach (var head in heads)
            if (head.Target == address) DrawHead(drawing, head, HoverBrush);
        drawing.Pop();
    }

    private int? FindTarget(Point position)
    {
        if (!hitBounds.Contains(position)) return null;
        double best = 9;
        int? target = null;
        foreach (var line in hitLines)
        {
            if (position.X < Math.Min(line.From.X, line.To.X) - 3 || position.X > Math.Max(line.From.X, line.To.X) + 3 ||
                position.Y < Math.Min(line.From.Y, line.To.Y) - 3 || position.Y > Math.Max(line.From.Y, line.To.Y) + 3) continue;
            var span = line.To - line.From;
            double progress = span.LengthSquared == 0 ? 0 : Math.Clamp((position - line.From) * span / span.LengthSquared, 0, 1);
            double distance = (position - (line.From + span * progress)).LengthSquared;
            if (distance > best || distance == best && line.Target != hoveredTarget) continue;
            best = distance;
            target = line.Target;
        }
        return target;
    }

    private void GridScrolled(object sender, ScrollChangedEventArgs e) => QueueRedraw();
    private void RowsChanged(object? sender, DataGridRowEventArgs e) => QueueRedraw();
    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SelectArrow(null);
        QueueRedraw();
    }
    private void GridResized(object sender, SizeChangedEventArgs e) => QueueRedraw();

    private void QueueRedraw()
    {
        if (redrawQueued || !IsVisible) return;
        redrawQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            redrawQueued = false;
            RenderBranches();
        });
    }

    private void RenderBranches()
    {
        // 更新保留绘图层，避免每滚动一行都重新安排表格和分支栏的布局。
        using var drawing = branchDrawing.RenderOpen();
        ClearScene();
        hitBounds = Rect.Empty;
        if (grid is not { IsVisible: true, Columns.Count: > 0 } table) return;
        var scroller = table.Template?.FindName("DG_ScrollViewer", table) as ScrollViewer ?? FindChild<ScrollViewer>(table);
        var viewport = scroller?.Template?.FindName("PART_ScrollContentPresenter", scroller) as ScrollContentPresenter
            ?? (scroller == null ? null : FindChild<ScrollContentPresenter>(scroller));
        if (viewport == null || viewport.ActualHeight <= 0) return;
        var clip = new Rect(viewport.TranslatePoint(default, this), viewport.RenderSize);
        var rows = new Dictionary<int, (double Top, double Height)>();
        CollectRows(viewport);
        if (rows.Count == 0) return;
        double left = clip.Left;
        clip.Width = Math.Min(clip.Width, Math.Min(table.Columns[0].ActualWidth, GutterWidth));
        if (clip.Width <= 0) return;
        hitBounds = clip;
        int first = rows.Keys.Min(), last = rows.Keys.Max();
        if (imageEdges is { } getEdges && imageRange != (first, last))
        {
            imageRange = (first, last);
            viewportEdges = getEdges(first, last);
        }
        int selected = table.SelectedIndex;
        if (arrangedRange != (first, last, selected))
        {
            arrangedRange = (first, last, selected);
            ArrangeBranches(first, last, selected);
        }

        var dpi = sceneDpi = VisualTreeHelper.GetDpi(this);
        var origin = PresentationSource.FromVisual(this) != null ? PointToScreen(default) : default;
        double PixelX(double x) => PixelCenter(x, origin.X, dpi.DpiScaleX);
        double PixelY(double y) => PixelCenter(y, origin.Y, dpi.DpiScaleY);
        double tip = PixelX(left + clip.Width - 3);
        double Y(int row, double fraction) => rows.TryGetValue(row, out var bounds)
            ? PixelY(bounds.Top + bounds.Height * fraction) : row < first ? clip.Top - 5 : clip.Bottom + 5;

        var visible = branches.Where(branch => branch.First <= last && branch.Last >= first).ToArray();
        int lastLane = visible.Length == 0 ? 0 : visible.Max(branch => branch.Lane);
        double laneSpacing = lastLane == 0 ? 0 : Math.Min(SparseLaneSpacing, Math.Max(0, clip.Width - 18) / lastLane);
        var targetRows = visible.Select(branch => branch.Target).ToHashSet();
        double SourceY(int row) => Y(row, targetRows.Contains(row) ? .26 : .5);
        double TargetY(int row) => Y(row, .56);
        var routes = visible.Select(branch =>
        {
            double x = PixelX(tip - 9 - branch.Lane * laneSpacing);
            double target = TargetY(branch.Target);
            double top = Math.Min(target, SourceY(branch.Edges[0].Source));
            double bottom = Math.Max(target, SourceY(branch.Edges[^1].Source));
            var jumps = branch.Edges.Where(edge => !edge.Conditional).ToArray();
            return new Route(branch, x, top, bottom,
                jumps.Length == 0 ? null : Math.Min(target, SourceY(jumps[0].Source)),
                jumps.Length == 0 ? null : Math.Max(target, SourceY(jumps[^1].Source)));
        }).ToArray();
        var routesByX = routes.OrderBy(route => route.X).ToArray();

        foreach (var route in routes)
        {
            int target = route.Branch.Target;
            if (route.SolidTop is double solidTop && route.SolidBottom is double solidBottom)
            {
                Add(target, new(route.X, route.Top), new(route.X, solidTop), true);
                Add(target, new(route.X, solidTop), new(route.X, solidBottom), false);
                Add(target, new(route.X, solidBottom), new(route.X, route.Bottom), true);
            }
            else Add(target, new(route.X, route.Top), new(route.X, route.Bottom), true);

            foreach (var edge in route.Branch.Edges)
                if (rows.ContainsKey(edge.Source)) Arm(route, SourceY(edge.Source), edge.Conditional);
            if (rows.ContainsKey(target))
            {
                var y = TargetY(target);
                Arm(route, y, route.SolidTop == null);
                heads.Add(new(target, new(tip, y), null));
            }
        }
        foreach (var edge in markers)
        {
            if (!rows.ContainsKey(edge.Source)) continue;
            double y = SourceY(edge.Source);
            double x = tip - 5;
            bool up = edge.Target < edge.Source;
            var end = new Point(x, y + (up ? -5 : 5));
            Add(edge.Target, new(tip, y), new(x, y), edge.Conditional);
            Add(edge.Target, new(x, y), end, edge.Conditional);
            heads.Add(new(edge.Target, end, up));
        }

        var selectedTargets = routes.Where(route => route.Branch.Target == selected ||
            route.Branch.Edges.Any(edge => edge.Source == selected)).Select(route => route.Branch.Target)
            .Concat(markers.Where(edge => edge.Source == selected).Select(edge => edge.Target)).ToHashSet();
        Brush ForTarget(int target) => target == selectedTarget || selectedTargets.Contains(target) ? SelectedBrush : NormalBrush;
        sceneClip = new RectangleGeometry(clip);
        sceneClip.Freeze();
        drawing.PushClip(sceneClip);
        DrawStrokes(drawing, strokes, ForTarget, dpi, highlight: false);
        foreach (var head in heads) DrawHead(drawing, head, ForTarget(head.Target));
        drawing.Pop();
        UpdateHover(pointer is { } position ? FindTarget(position) : null, repaint: true);

        void Add(int target, Point from, Point to, bool dashed)
        {
            if (from == to) return;
            var line = new HitLine(target, from, to);
            hitLines.Add(line);
            strokes.Add(new(line, dashed));
        }

        void Arm(Route route, double y, bool dashed)
        {
            // 断开横线的交叉点，只有指向同一地址的线显示为合流。
            double x = route.X;
            foreach (var other in routesByX)
            {
                double crossing = other.X;
                if (crossing <= x || y < other.Top || y > other.Bottom) continue;
                double stop = crossing - 1.15;
                if (stop > x) Add(route.Branch.Target, new(x, y), new(stop, y), dashed);
                x = crossing + 1.15;
            }
            if (tip > x) Add(route.Branch.Target, new(x, y), new(tip, y), dashed);
        }

        void CollectRows(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is not DataGridRow row) { CollectRows(child); continue; }
                int index = row.GetIndex();
                if (index < 0 || !row.IsVisible || row.ActualHeight <= 0) continue;
                double top = row.TranslatePoint(default, this).Y;
                if (top < clip.Bottom && top + row.ActualHeight > clip.Top) rows[index] = (top, row.ActualHeight);
            }
        }
    }

    private void ClearScene()
    {
        hitLines.Clear();
        strokes.Clear();
        heads.Clear();
        sceneClip = null;
        UpdateHover(null);
    }

    private static void DrawStrokes(DrawingContext drawing, IEnumerable<Stroke> lines, Func<int, Brush> brush,
        DpiScale dpi, bool highlight)
    {
        var groups = lines.GroupBy(stroke => (Color: brush(stroke.Line.Target), stroke.Dashed,
            Vertical: stroke.Line.From.X == stroke.Line.To.X));
        foreach (var group in groups)
        {
            var geometry = new StreamGeometry();
            using (var path = geometry.Open())
                foreach (var stroke in group)
                {
                    path.BeginFigure(stroke.Line.From, false, false);
                    path.LineTo(stroke.Line.To, true, false);
                }
            geometry.Freeze();
            double scale = group.Key.Vertical ? dpi.DpiScaleX : dpi.DpiScaleY;
            double pixels = highlight ? 2 : 1;
            var pen = new Pen(group.Key.Color, pixels / scale);
            if (group.Key.Dashed) pen.DashStyle = new DashStyle([3 / pixels, 2 / pixels], 0);
            pen.Freeze();
            drawing.DrawGeometry(null, pen, geometry);
        }
    }

    private static void DrawHead(DrawingContext drawing, ArrowHead arrow, Brush brush)
    {
        var head = new StreamGeometry();
        Vector side = arrow.Up == null ? new(0, 2) : new(2, 0);
        Vector back = arrow.Up == null ? new(-4, 0) : new(0, arrow.Up.Value ? 4 : -4);
        using (var path = head.Open())
        {
            path.BeginFigure(arrow.Tip + back + side, true, true);
            path.LineTo(arrow.Tip, true, false);
            path.LineTo(arrow.Tip + back - side, true, false);
        }
        head.Freeze();
        drawing.DrawGeometry(brush, null, head);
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
