using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public sealed class AssemblyBranchGutter : FrameworkElement
{
    public const double GutterWidth = 34;
    private const int LaneCount = 5;
    private const double LaneSpacing = 4.5;
    private readonly record struct Branch(int Source, int Target, int Lane);
    private static readonly Pen NormalPen = CreatePen(Color.FromRgb(126, 144, 167), 1);
    private static readonly Pen SelectedPen = CreatePen(Color.FromRgb(55, 108, 195), 1.7);
    private readonly Dictionary<int, List<Branch>> endpoints = [];
    private readonly List<(int First, int Last)>[] tracks = Enumerable.Range(0, LaneCount)
        .Select(_ => new List<(int First, int Last)>()).ToArray();
    private DataGrid? grid;
    private bool redrawQueued;

    public AssemblyBranchGutter()
    {
        IsHitTestVisible = false;
        Focusable = false;
        Loaded += (_, _) => QueueRedraw();
        IsVisibleChanged += (_, _) => QueueRedraw();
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
            old.ColumnDisplayIndexChanged -= ColumnMoved;
        }
        this.grid = grid;
        grid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(GridScrolled), true);
        grid.LoadingRow += RowsChanged;
        grid.UnloadingRow += RowsChanged;
        grid.SelectionChanged += SelectionChanged;
        grid.SizeChanged += GridResized;
        grid.ColumnDisplayIndexChanged += ColumnMoved;
        QueueRedraw();
    }

    public void SetInstructions(IReadOnlyList<ClientFunctionInstruction>? instructions)
    {
        endpoints.Clear();
        foreach (var track in tracks) track.Clear();
        if (instructions is { Count: > 0 })
        {
            var indexes = new Dictionary<uint, int>(instructions.Count);
            for (int i = 0; i < instructions.Count; i++) indexes.Add(instructions[i].Rva, i);
            var sourcesByTarget = new Dictionary<int, List<int>>();
            for (int source = 0; source < instructions.Count; source++)
            {
                var row = instructions[source];
                if (row.Flow is not ("ConditionalBranch" or "UnconditionalBranch") ||
                    row.TargetRva is not { } address || !indexes.TryGetValue(address, out var target)) continue;
                if (!sourcesByTarget.TryGetValue(target, out var sources)) sourcesByTarget.Add(target, sources = []);
                sources.Add(source);
            }
            // 同一目标共用一条竖线。区间不相交时复用通道，拥挤时优先复用最早结束的一条。
            int[] ends = Enumerable.Repeat(-1, LaneCount).ToArray();
            foreach (var (target, sources) in sourcesByTarget.OrderBy(pair => Math.Min(pair.Key, pair.Value[0])))
            {
                int start = Math.Min(target, sources[0]), end = Math.Max(target, sources[^1]);
                int lane = Array.FindIndex(ends, last => last < start);
                if (lane < 0) lane = Array.IndexOf(ends, ends.Min());
                ends[lane] = Math.Max(ends[lane], end);
                var track = tracks[lane];
                if (track.Count > 0 && start <= track[^1].Last)
                    track[^1] = (track[^1].First, ends[lane]);
                else
                    track.Add((start, end));
                foreach (int source in sources)
                {
                    var branch = new Branch(source, target, lane);
                    AddEndpoint(source, branch);
                    if (target != source) AddEndpoint(target, branch);
                }
            }
        }
        QueueRedraw();
    }

    private void AddEndpoint(int row, Branch branch)
    {
        if (!endpoints.TryGetValue(row, out var edges)) endpoints.Add(row, edges = []);
        edges.Add(branch);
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
        if (grid is not { IsVisible: true, Columns.Count: > 0 } || endpoints.Count == 0 ||
            FindChild<ScrollContentPresenter>(grid) is not { ActualHeight: > 0 } viewport) return;
        var clip = new Rect(viewport.TranslatePoint(default, this), viewport.RenderSize);
        var centers = new Dictionary<int, double>();
        double? columnLeft = null;
        CollectRows(viewport);
        if (columnLeft is not { } left || centers.Count == 0) return;
        clip.Intersect(new Rect(left, clip.Top, Math.Min(grid.Columns[0].ActualWidth, GutterWidth), clip.Height));
        if (clip.IsEmpty) return;

        int first = centers.Keys.Min(), last = centers.Keys.Max();
        var branches = new HashSet<Branch>();
        foreach (int row in centers.Keys)
            if (endpoints.TryGetValue(row, out var edges)) branches.UnionWith(edges);
        if (endpoints.TryGetValue(grid.SelectedIndex, out var selected))
            foreach (var edge in selected)
                if (Math.Min(edge.Source, edge.Target) < first && last < Math.Max(edge.Source, edge.Target))
                    branches.Add(edge);
        drawing.PushClip(new RectangleGeometry(clip));
        for (int lane = 0; lane < LaneCount; lane++)
        {
            // 两端都在视口外时，区间索引能直接找到穿过当前屏幕的轨道。
            var track = tracks[lane];
            int lo = 0, hi = track.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (track[mid].Last <= last) lo = mid + 1;
                else hi = mid;
            }
            if (lo < track.Count && track[lo].First < first)
                drawing.DrawLine(NormalPen, new(Trunk(lane), clip.Top), new(Trunk(lane), clip.Bottom));
        }
        foreach (var branch in branches)
            if (!Selected(branch)) Draw(branch, NormalPen);
        foreach (var branch in branches)
            if (Selected(branch)) Draw(branch, SelectedPen);
        drawing.Pop();

        bool Selected(Branch edge) => edge.Source == grid.SelectedIndex || edge.Target == grid.SelectedIndex;
        double Center(int row) => centers.TryGetValue(row, out var y) ? y : row < first ? clip.Top - 5 : clip.Bottom + 5;
        double Trunk(int lane) => left + 4 + (LaneCount - 1 - lane) * LaneSpacing;

        void Draw(Branch edge, Pen pen)
        {
            double target = Center(edge.Target), source = Center(edge.Source);
            if (edge.Target == edge.Source) source -= 6;
            double trunk = Trunk(edge.Lane);
            double tip = left + GutterWidth - 3;
            drawing.DrawLine(pen, new(tip, source), new(trunk, source));
            drawing.DrawLine(pen, new(trunk, source), new(trunk, target));
            drawing.DrawLine(pen, new(trunk, target), new(tip, target));
            drawing.DrawLine(pen, new(tip - 4, target - 3), new(tip, target));
            drawing.DrawLine(pen, new(tip - 4, target + 3), new(tip, target));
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
                centers[index] = top + row.ActualHeight / 2;
                if (!columnLeft.HasValue)
                {
                    // 列模板可在文字与单元格之间插入 ContentPresenter 或装饰层。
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

    private static Pen CreatePen(Color color, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness);
        pen.Freeze();
        return pen;
    }
}
