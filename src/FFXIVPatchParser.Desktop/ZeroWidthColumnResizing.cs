using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace FFXIVPatchParser.Desktop;

internal sealed class ZeroWidthColumnResizing
{
    private const double GripWidth = 6;
    private static readonly ConditionalWeakTable<DataGrid, ZeroWidthColumnResizing> handlers = new();

    private readonly DataGrid grid;
    private IReadOnlyList<DataGridColumn> resizing = [];
    private double start;

    public static void Enable(DataGrid grid) => handlers.GetValue(grid, static owner => new(owner));

    private ZeroWidthColumnResizing(DataGrid grid)
    {
        this.grid = grid;
        grid.AddHandler(Mouse.QueryCursorEvent, new QueryCursorEventHandler(QueryCursor), handledEventsToo: true);
        grid.PreviewMouseLeftButtonDown += Start;
        grid.PreviewMouseMove += Resize;
        grid.PreviewMouseLeftButtonUp += Complete;
        grid.LostMouseCapture += LostCapture;
        grid.PreviewKeyDown += Cancel;
    }

    private void QueryCursor(object sender, QueryCursorEventArgs e)
    {
        if (resizing.Count == 0 && ColumnsUnderPointer(e).Count == 0) return;
        e.Cursor = Cursors.SizeWE;
        e.Handled = true;
    }

    private IReadOnlyList<DataGridColumn> ColumnsUnderPointer(MouseEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            SqPackBrowser.FindAncestor<DataGridColumnHeadersPresenter>(source) is not { } headers)
            return [];
        var point = e.GetPosition(headers);
        if (point.Y < 0 || point.Y >= headers.ActualHeight) return [];
        var viewer = SqPackBrowser.FindAncestor<ScrollViewer>(headers);
        return ColumnsAtBoundary(grid, point.X, headers.ActualWidth, viewer?.HorizontalOffset ?? 0);
    }

    internal static IReadOnlyList<DataGridColumn> ColumnsAtBoundary(DataGrid grid, double position, double viewportWidth, double horizontalOffset)
    {
        if (!grid.CanUserResizeColumns || position < 0 || position >= viewportWidth) return [];
        List<DataGridColumn>? matches = null;
        var bestDistance = double.PositiveInfinity;
        double matchedStart = 0, matchedBoundary = 0;
        double start = 0;
        for (var index = 0; index < grid.Columns.Count; index++)
        {
            var column = grid.ColumnFromDisplayIndex(index);
            if (column.Visibility != Visibility.Visible) continue;
            var width = column.Width;
            if (column.CanUserResize && column.MaxWidth > 0 && width.IsAbsolute && width.Value == 0)
            {
                var frozen = index < grid.FrozenColumnCount;
                var boundary = frozen ? start : start - horizontalOffset;
                var visibleStart = frozen ? 0 : grid.NonFrozenColumnsViewportHorizontalOffset;
                if (boundary >= visibleStart && boundary <= viewportWidth)
                {
                    // 边界右侧恢复重合的零宽列，左侧仍可拖动前一列的原生拖柄。
                    var left = Math.Max(visibleStart, Math.Min(boundary, viewportWidth - GripWidth));
                    if (position >= left && position < left + GripWidth)
                    {
                        var distance = Math.Abs(position - boundary);
                        if (distance < bestDistance)
                        {
                            bestDistance = distance;
                            matchedStart = start;
                            matchedBoundary = boundary;
                            matches ??= [];
                            matches.Clear();
                        }
                        if (start == matchedStart && boundary == matchedBoundary) matches?.Add(column);
                    }
                }
            }
            start += double.IsNaN(width.DisplayValue) ? column.ActualWidth : width.DisplayValue;
        }
        return matches ?? [];
    }

    private void Start(object sender, MouseButtonEventArgs e)
    {
        var columns = ColumnsUnderPointer(e);
        if (columns.Count == 0 || !grid.CaptureMouse()) return;
        resizing = columns;
        start = e.GetPosition(grid).X;
        e.Handled = true;
    }

    private void Resize(object sender, MouseEventArgs e)
    {
        if (resizing.Count == 0) return;
        if (resizing.Any(column => !grid.Columns.Contains(column))) { End(); return; }
        SetWidths(resizing, e.GetPosition(grid).X - start);
        e.Handled = true;
    }

    private void Complete(object sender, MouseButtonEventArgs e)
    {
        if (resizing.Count == 0) return;
        End();
        e.Handled = true;
    }

    private void Cancel(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || resizing.Count == 0) return;
        foreach (var column in resizing.Where(grid.Columns.Contains)) column.Width = new DataGridLength(0);
        End();
        e.Handled = true;
    }

    private void LostCapture(object sender, MouseEventArgs e)
    {
        if (e.OriginalSource == grid) resizing = [];
    }

    private void End()
    {
        resizing = [];
        grid.ReleaseMouseCapture();
    }

    private static void SetWidths(IReadOnlyList<DataGridColumn> columns, double distance)
    {
        var width = Math.Max(0, distance) / columns.Count;
        foreach (var column in columns) column.Width = new DataGridLength(Math.Min(width, column.MaxWidth));
    }
}
