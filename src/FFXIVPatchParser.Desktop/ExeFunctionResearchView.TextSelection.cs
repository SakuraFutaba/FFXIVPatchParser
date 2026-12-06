using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    private readonly record struct AssemblyTextPoint(int Row, int Column, int Offset);

    private sealed class AssemblySelectionOverlay(ExeFunctionResearchView owner) : Adorner(owner.AssemblyRows)
    {
        protected override void OnRender(DrawingContext context) => owner.DrawAssemblySelection(context);
    }

    private readonly HashSet<DataGridRow> assemblyVisibleRows = [];
    private AssemblySelectionOverlay? assemblySelectionOverlay;
    private AssemblyTextPoint? assemblyDragStart;
    private (AssemblyTextPoint Start, AssemblyTextPoint End)? assemblyTextRange;
    private Point assemblyDragOrigin;
    private bool assemblyDragging;
    private bool assemblyOwnsCapture;
    private DispatcherTimer? assemblyDragScroll;

    private void InitializeAssemblyTextSelection()
    {
        AssemblyRows.LoadingRow += (_, e) => { assemblyVisibleRows.Add(e.Row); assemblySelectionOverlay?.InvalidateVisual(); };
        AssemblyRows.UnloadingRow += (_, e) => { assemblyVisibleRows.Remove(e.Row); assemblySelectionOverlay?.InvalidateVisual(); };
        AssemblyRows.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) =>
            assemblySelectionOverlay?.InvalidateVisual()));
        AssemblyRows.SizeChanged += (_, _) => assemblySelectionOverlay?.InvalidateVisual();
        AssemblyRows.Unloaded += (_, _) =>
        {
            EndAssemblyDrag();
            if (assemblySelectionOverlay != null)
                AdornerLayer.GetAdornerLayer(AssemblyRows)?.Remove(assemblySelectionOverlay);
            assemblySelectionOverlay = null;
        };
        AssemblyRows.Loaded += (_, _) => RefreshAssemblySelection();
        AssemblyRows.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            EndAssemblyDrag();
            EndPointerHover();
            ClearAssemblyTextSelection();
            if (Keyboard.Modifiers == ModifierKeys.None && AssemblyBranches.TrySelectArrow(e.GetPosition(AssemblyBranches)))
            {
                e.Handled = true;
                if (!AssemblyPage.IsKeyboardFocusWithin) AssemblyPage.Focus();
                return;
            }
            if (e.ClickCount != 1 || Keyboard.Modifiers != ModifierKeys.None ||
                e.OriginalSource is DependencyObject source && SqPackBrowser.FindAncestor<Thumb>(source) != null) return;
            assemblyDragOrigin = e.GetPosition(AssemblyRows);
            if (AssemblyTextAt(assemblyDragOrigin) is not { } anchor || !Mouse.Capture(AssemblyRows, CaptureMode.SubTree)) return;
            assemblyDragStart = anchor;
            assemblyOwnsCapture = true;
            e.Handled = true;
            if (!AssemblyRows.IsKeyboardFocusWithin) Keyboard.Focus(AssemblyRows);
        }), true);
        AssemblyRows.AddHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler((_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || assemblyDragStart == null) return;
            var point = e.GetPosition(AssemblyRows);
            if (!assemblyDragging)
            {
                if (Math.Abs(point.X - assemblyDragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(point.Y - assemblyDragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                assemblyDragging = true;
                if (AssemblyRows.SelectedIndex >= 0) AssemblyRows.SelectedIndex = -1;
            }
            e.Handled = true;
            UpdateAssemblyDrag(point);
        }), true);
        AssemblyRows.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || assemblyDragStart is not { } anchor) return;
            e.Handled = true;
            if (assemblyDragging) UpdateAssemblyDrag(e.GetPosition(AssemblyRows));
            else if (AssemblyRows.SelectedIndex != anchor.Row) AssemblyRows.SelectedIndex = anchor.Row;
            EndAssemblyDrag();
        }), true);
        AssemblyRows.LostMouseCapture += (_, _) =>
        {
            if (assemblyOwnsCapture && Mouse.Captured != AssemblyRows) EndAssemblyDrag();
        };
        AssemblyRows.SelectionChanged += (_, _) =>
        {
            if (!assemblyDragging) ClearAssemblyTextSelection();
        };
        CommandManager.AddPreviewCanExecuteHandler(AssemblyRows, (_, e) =>
        {
            if (e.Command != ApplicationCommands.Copy || assemblyTextRange == null) return;
            e.CanExecute = true;
            e.Handled = true;
        });
        CommandManager.AddPreviewExecutedHandler(AssemblyRows, async (_, e) =>
        {
            if (e.Command != ApplicationCommands.Copy || assemblyTextRange is not { } range ||
                PresentationSource.FromVisual(AssemblyRows) is not HwndSource source) return;
            e.Handled = true;
            var handle = source.Handle;
            var text = await ReadAssemblySelectionAsync(range.Start, range.End);
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                if (!await Task.Run(() => ClipboardText.TryCopyAsync(handle, text)))
                    MainWindow.Notify(this, "剪贴板正在使用，请再试一次。");
            }
            catch (System.ComponentModel.Win32Exception ex) { MainWindow.Notify(this, "复制失败：" + ex.Message); }
        });
    }

    private void EndAssemblyDrag()
    {
        assemblyDragStart = null;
        assemblyDragging = false;
        assemblyDragScroll?.Stop();
        if (!assemblyOwnsCapture) return;
        assemblyOwnsCapture = false;
        if (Mouse.Captured == AssemblyRows) Mouse.Capture(null);
    }

    private void UpdateAssemblyDrag(Point point)
    {
        if (assemblyDragStart is not { } start) return;
        if (AssemblyTextAt(point) is { } end)
        {
            assemblyDragScroll?.Stop();
            SetAssemblyTextRange(start, end);
            return;
        }
        if (point.Y >= AssemblyRows.ColumnHeaderHeight && point.Y < AssemblyRows.ActualHeight)
        {
            assemblyDragScroll?.Stop();
            return;
        }
        if (assemblyDragScroll == null)
        {
            assemblyDragScroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
            assemblyDragScroll.Tick += (_, _) => ScrollAssemblyDrag();
        }
        assemblyDragScroll.Start();
    }

    private void ScrollAssemblyDrag()
    {
        if (assemblyDragStart is not { } start || Mouse.LeftButton != MouseButtonState.Pressed)
        {
            EndAssemblyDrag();
            return;
        }
        var point = Mouse.GetPosition(AssemblyRows);
        if (AssemblyRows.Template.FindName("DG_ScrollViewer", AssemblyRows) is not ScrollViewer scroll) return;
        bool up = point.Y < AssemblyRows.ColumnHeaderHeight;
        if (!up && point.Y < AssemblyRows.ActualHeight) { assemblyDragScroll?.Stop(); return; }
        if (up) scroll.LineUp(); else scroll.LineDown();
        double x = Math.Clamp(point.X, 1, Math.Max(1, AssemblyRows.ActualWidth - SystemParameters.VerticalScrollBarWidth - 1));
        double y = up ? AssemblyRows.ColumnHeaderHeight + 2 : AssemblyRows.ActualHeight - SystemParameters.HorizontalScrollBarHeight - 2;
        for (int delta = 0; delta < 48; delta += 4)
            if (AssemblyTextAt(new Point(x, y + (up ? delta : -delta))) is { } end)
            {
                SetAssemblyTextRange(start, end);
                return;
            }
    }

    private void SetAssemblyTextRange(AssemblyTextPoint start, AssemblyTextPoint end)
    {
        if ((start.Row, start.Column, start.Offset).CompareTo((end.Row, end.Column, end.Offset)) > 0) (start, end) = (end, start);
        (AssemblyTextPoint, AssemblyTextPoint)? next = start == end ? null : (start, end);
        if (assemblyTextRange == next) return;
        assemblyTextRange = next;
        RefreshAssemblySelection();
    }

    private bool HasAssemblyTextSelectionAt(Point point)
    {
        if (assemblyTextRange is not { } range || AssemblyTextAt(point) is not { } hit) return false;
        var position = (hit.Row, hit.Column, hit.Offset);
        return position.CompareTo((range.Start.Row, range.Start.Column, range.Start.Offset)) >= 0 &&
               position.CompareTo((range.End.Row, range.End.Column, range.End.Offset)) <= 0;
    }

    private void RefreshAssemblySelection()
    {
        if (assemblyTextRange != null && assemblySelectionOverlay == null && AdornerLayer.GetAdornerLayer(AssemblyRows) is { } layer)
        {
            assemblySelectionOverlay = new AssemblySelectionOverlay(this) { IsHitTestVisible = false };
            layer.Add(assemblySelectionOverlay);
        }
        assemblySelectionOverlay?.InvalidateVisual();
    }

    private DataGridRow? AssemblyRowAt(Point point) => AssemblyRows.InputHitTest(point) is DependencyObject element
        ? ItemsControl.ContainerFromElement(AssemblyRows, element) as DataGridRow : null;

    private AssemblyTextPoint? AssemblyTextAt(Point point)
    {
        if (AssemblyRowAt(point) is not { } row) return null;
        int index = row.GetIndex();
        if (index < 0) return null;
        for (int col = 0; col < AssemblyRows.Columns.Count; col++)
        {
            if (CellText(AssemblyRows.Columns[col].GetCellContent(row)) is not { } block) continue;
            var local = AssemblyRows.TranslatePoint(point, block);
            if (local.X > block.ActualWidth && col + 1 < AssemblyRows.Columns.Count) continue;
            if (TryGetAssemblyTextPosition(block, local) is { } position)
                return new(index, col, new TextRange(block.ContentStart, position).Text.Length);
        }
        return null;
    }

    private static TextBlock? CellText(DependencyObject? visual)
    {
        if (visual is TextBlock text) return text;
        for (int i = 0; visual != null && i < VisualTreeHelper.GetChildrenCount(visual); i++)
            if (CellText(VisualTreeHelper.GetChild(visual, i)) is { } child) return child;
        return null;
    }

    private static TextPointer AssemblyCharacterAt(TextBlock block, int offset)
    {
        for (var p = block.ContentStart; p != null; p = p.GetNextContextPosition(LogicalDirection.Forward))
        {
            int length = p.GetTextRunLength(LogicalDirection.Forward);
            if (length == 0) continue;
            if (offset <= length) return p.GetPositionAtOffset(offset, LogicalDirection.Forward) ?? block.ContentEnd;
            offset -= length;
        }
        return block.ContentEnd;
    }

    private void DrawAssemblySelection(DrawingContext dc)
    {
        if (assemblyTextRange is not { } range) return;
        dc.PushClip(new RectangleGeometry(new Rect(0, AssemblyRows.ColumnHeaderHeight, AssemblyRows.ActualWidth,
            Math.Max(0, AssemblyRows.ActualHeight - AssemblyRows.ColumnHeaderHeight))));
        dc.PushOpacity(.65);
        var highlight = (Brush)FindResource("AssemblySelection");
        foreach (var row in assemblyVisibleRows)
        {
            int index = row.GetIndex();
            if (index < range.Start.Row || index > range.End.Row || !row.IsArrangeValid || !row.IsDescendantOf(AssemblyRows)) continue;
            int first = index == range.Start.Row ? range.Start.Column : 0;
            int last = index == range.End.Row ? range.End.Column : AssemblyRows.Columns.Count - 1;
            for (int col = first; col <= last; col++)
            {
                if (CellText(AssemblyRows.Columns[col].GetCellContent(row)) is not { IsArrangeValid: true, IsMeasureValid: true } block) continue;
                var start = index == range.Start.Row && col == first ? AssemblyCharacterAt(block, range.Start.Offset) : block.ContentStart;
                var end = index == range.End.Row && col == last ? AssemblyCharacterAt(block, range.End.Offset) : block.ContentEnd;
                if (start.CompareTo(end) >= 0) continue;
                Rect left, right;
                try
                {
                    left = start.GetCharacterRect(LogicalDirection.Forward);
                    right = end.GetCharacterRect(LogicalDirection.Backward);
                }
                catch (ArgumentException) { continue; }
                if (left.IsEmpty || right.IsEmpty) continue;
                var rect = Rect.Intersect(new Rect(left.TopLeft, right.BottomRight), new Rect(block.RenderSize));
                if (!rect.IsEmpty) dc.DrawRectangle(highlight, null, block.TransformToAncestor(AssemblyRows).TransformBounds(rect));
            }
        }
        dc.Pop();
        dc.Pop();
    }

    private async Task<string?> ReadAssemblySelectionAsync(AssemblyTextPoint start, AssemblyTextPoint end)
    {
        var source = AssemblyRows.ItemsSource;
        var text = new StringBuilder();
        bool useDecimal = AssemblyNumberFormatIndex == 1;
        for (int index = start.Row; index <= end.Row; index++)
        {
            if (index > start.Row)
            {
                if ((index - start.Row) % 256 == 0) await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                text.AppendLine();
            }
            if (!ReferenceEquals(source, AssemblyRows.ItemsSource) || index >= AssemblyRows.Items.Count ||
                AssemblyRows.Items[index] is not AssemblyRow row) return null;
            int first = index == start.Row ? start.Column : 0;
            int last = index == end.Row ? end.Column : AssemblyRows.Columns.Count - 1;
            for (int col = first; col <= last; col++)
            {
                if (col > first) text.Append('\t');
                string cell = col switch
                {
                    0 => row.Address,
                    1 => row.MachineCode,
                    _ => string.Concat((useDecimal ? row.DecimalInstruction : row.HexInstruction)?.Select(part => part.Text) ?? []) +
                         AssemblySyntaxText.CommentSuffix(row.Comment, row.CommentPrefix)
                };
                int from = index == start.Row && col == first ? Math.Min(start.Offset, cell.Length) : 0;
                int to = index == end.Row && col == last ? Math.Min(end.Offset, cell.Length) : cell.Length;
                text.Append(cell.AsSpan(from, to - from));
            }
        }
        return text.ToString();
    }

    private void ClearAssemblyTextSelection()
    {
        if (assemblyTextRange == null) return;
        assemblyTextRange = null;
        assemblySelectionOverlay?.InvalidateVisual();
    }
}
