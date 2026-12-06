using ICSharpCode.AvalonEdit.Rendering;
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
    internal readonly record struct AssemblyHighlightRange(TextBlock Block, int Start, int Length);

    internal readonly HashSet<AssemblySelectionBackground> AssemblyBackgrounds = [];
    private AssemblyTextPoint? assemblyDragStart;
    private (AssemblyTextPoint Start, AssemblyTextPoint End)? assemblyTextRange;
    private AssemblyTextPoint? assemblyCaret;
    private (AssemblyHighlightRange Range, object Item)[] assemblyHover = [];
    internal Func<TextBlock, int, (int Start, int Length)?>? AssemblySemanticRangeAtOffset { get; set; }

    internal void SetAssemblyHoverRange(TextBlock? block, int start = 0, int length = 0)
    {
        SetAssemblyHoverRanges(block == null ? [] : [new(block, start, length)]);
    }

    internal void SetAssemblyHoverRanges(params AssemblyHighlightRange[] ranges)
    {
        (AssemblyHighlightRange Range, object Item)[] next = [.. ranges
            .Where(range => range.Start >= 0 && range.Length > 0 && range.Block?.DataContext != null)
            .Distinct().Select(range => (range, range.Block.DataContext))];
        if (next.Length == assemblyHover.Length && next.Select((hover, index) =>
            hover.Range == assemblyHover[index].Range && ReferenceEquals(hover.Item, assemblyHover[index].Item)).All(equal => equal)) return;
        assemblyHover = next;
        RefreshAssemblySelection();
    }

    private Point assemblyDragOrigin;
    private bool assemblyDragging;
    private bool assemblyOwnsCapture;
    private DispatcherTimer? assemblyDragScroll;

    private void InitializeAssemblyTextSelection()
    {
        AssemblyRows.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) =>
            RefreshAssemblySelection()));
        AssemblyRows.IsKeyboardFocusWithinChanged += (_, _) => RefreshAssemblySelection();
        AssemblyRows.SizeChanged += (_, _) => RefreshAssemblySelection();
        AssemblyRows.Unloaded += (_, _) => EndAssemblyDrag();
        AssemblyRows.Loaded += (_, _) => RefreshAssemblySelection();
        AssemblyRows.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || AssemblySyntaxText.IsLocationLink(e.OriginalSource)) return;
            if (e.OriginalSource is DependencyObject foldSource &&
                SqPackBrowser.FindAncestor<Button>(foldSource) is { Name: "AssemblyFoldButton" }) return;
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
                assemblyCaret = null;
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
            else
            {
                AssemblyRows.SelectedIndex = anchor.Row;
                assemblyCaret = anchor;
                RefreshAssemblySelection();
            }
            EndAssemblyDrag();
        }), true);
        AssemblyRows.LostMouseCapture += (_, _) =>
        {
            if (assemblyOwnsCapture && Mouse.Captured != AssemblyRows) EndAssemblyDrag();
        };
        AssemblyRows.SelectionChanged += (_, _) =>
        {
            assemblyCaret = null;
            if (!assemblyDragging) ClearAssemblyTextSelection();
            RefreshAssemblySelection();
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

    private Geometry? assemblySelectionGeometry;

    private bool assemblyLayoutRefreshPending;

    internal void RefreshAssemblySelection()
    {
        InvalidateAssemblyBackgrounds();
        if (assemblyLayoutRefreshPending || assemblyTextRange == null && assemblyCaret == null && assemblyHover.Length == 0) return;
        assemblyLayoutRefreshPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            assemblyLayoutRefreshPending = false;
            InvalidateAssemblyBackgrounds();
        });
    }

    private void InvalidateAssemblyBackgrounds()
    {
        assemblySelectionGeometry = null;
        foreach (var background in AssemblyBackgrounds) background.InvalidateVisual();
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

    private void DrawAssemblyCaretAndHover(DrawingContext dc, DataGridRow row)
    {
        if (assemblyTextRange == null && assemblyCaret is { } caret && row.GetIndex() == caret.Row && AssemblyRows.SelectedIndex == caret.Row &&
            CellText(AssemblyRows.Columns[caret.Column].GetCellContent(row)) is { } block)
        {
            if (AssemblySemanticRangeAtOffset?.Invoke(block, caret.Offset) is { } span &&
                !assemblyHover.Any(hover => ReferenceEquals(row.Item, hover.Item) && ReferenceEquals(block.DataContext, hover.Item) &&
                    hover.Range == new AssemblyHighlightRange(block, span.Start, span.Length)))
                DrawAssemblySpan(dc, block, span.Start, span.Length, false);
            if (block is AssemblySyntaxText syntax)
            {
                foreach (int offset in syntax.MatchingBrackets(caret.Offset))
                    DrawAssemblySpan(dc, block, offset, 1, true);
            }
            if (AssemblyRows.IsKeyboardFocusWithin && AssemblyOffsetRect(block, caret.Offset) is { } pos &&
                AssemblyCellBounds(block) is { } clip)
            {
                dc.PushClip(new RectangleGeometry(clip));
                dc.DrawLine(new Pen(CodeEditorPalette.Caret, 1), pos.TopLeft, pos.BottomLeft);
                dc.Pop();
            }
        }
        foreach (var (range, item) in assemblyHover)
            if (ReferenceEquals(row.Item, item) && ReferenceEquals(range.Block.DataContext, item) &&
                ReferenceEquals(SqPackBrowser.FindAncestor<DataGridRow>(range.Block), row))
                DrawAssemblySpan(dc, range.Block, range.Start, range.Length, false, pointer: true);
    }

    internal void DrawAssemblyRowSelection(DrawingContext dc, DataGridRow row)
    {
        if (!row.IsArrangeValid || !row.IsDescendantOf(AssemblyRows)) return;
        if (assemblyTextRange == null && assemblyCaret == null && assemblyHover.Length == 0) return;
        var origin = row.TranslatePoint(new Point(), AssemblyRows);
        dc.PushClip(new RectangleGeometry(new Rect(row.RenderSize)));
        dc.PushTransform(new TranslateTransform(-origin.X, -origin.Y));
        if (assemblyTextRange is { } range)
        {
            assemblySelectionGeometry ??= BuildAssemblySelectionGeometry(range);
            var fill = AssemblyRows.IsKeyboardFocusWithin ? CodeEditorPalette.Selection : CodeEditorPalette.InactiveSelection;
            dc.DrawGeometry(fill, null, assemblySelectionGeometry);
        }
        DrawAssemblyCaretAndHover(dc, row);
        dc.Pop();
        dc.Pop();
    }

    private Geometry BuildAssemblySelectionGeometry((AssemblyTextPoint Start, AssemblyTextPoint End) range)
    {
        var builder = new BackgroundGeometryBuilder { CornerRadius = 3 };
        var rows = AssemblyBackgrounds.Select(background => background.Row).OfType<DataGridRow>()
            .Where(row => row.IsArrangeValid && row.IsDescendantOf(AssemblyRows)).OrderBy(row => row.GetIndex());
        foreach (var row in rows)
        {
            int index = row.GetIndex();
            if (index < range.Start.Row || index > range.End.Row) continue;
            var bounds = row.TransformToAncestor(AssemblyRows).TransformBounds(new Rect(row.RenderSize));
            double left = bounds.Left, right = bounds.Right;
            if (index == range.Start.Row)
            {
                if (CellText(AssemblyRows.Columns[range.Start.Column].GetCellContent(row)) is not { } block ||
                    AssemblyOffsetRect(block, range.Start.Offset) is not { } start || AssemblyCellBounds(block) is not { } clip) continue;
                left = Math.Clamp(start.Left, clip.Left, clip.Right);
            }
            if (index == range.End.Row)
            {
                if (CellText(AssemblyRows.Columns[range.End.Column].GetCellContent(row)) is not { } block ||
                    AssemblyOffsetRect(block, range.End.Offset) is not { } end || AssemblyCellBounds(block) is not { } clip) continue;
                right = Math.Clamp(end.Left, clip.Left, clip.Right);
            }
            if (right > left) builder.AddRectangle(left, bounds.Top, right, bounds.Bottom);
        }
        return builder.CreateGeometry() ?? Geometry.Empty;
    }

    private Rect? AssemblyCellBounds(TextBlock block)
    {
        if (SqPackBrowser.FindAncestor<DataGridCell>(block) is not { IsArrangeValid: true } cell ||
            !cell.IsDescendantOf(AssemblyRows)) return null;
        var bounds = cell.TransformToAncestor(AssemblyRows).TransformBounds(new Rect(cell.RenderSize));
        double viewportRight = AssemblyRows.ActualWidth;
        double left = Math.Clamp(bounds.Left, 0, viewportRight);
        if (!cell.Column.IsFrozen && AssemblyRows.FrozenColumnCount > 0 &&
            SqPackBrowser.FindAncestor<DataGridRow>(cell) is { } row)
        {
            var lastFrozen = AssemblyRows.ColumnFromDisplayIndex(AssemblyRows.FrozenColumnCount - 1);
            if (SqPackBrowser.FindAncestor<DataGridCell>(lastFrozen.GetCellContent(row)) is { } frozen)
            {
                double boundary = frozen.TranslatePoint(new Point(frozen.ActualWidth, 0), AssemblyRows).X;
                left = Math.Clamp(Math.Max(left, boundary), 0, viewportRight);
            }
        }
        double right = Math.Clamp(bounds.Right, left, viewportRight);
        return new Rect(left, bounds.Top, right - left, bounds.Height);
    }

    private Rect? AssemblyOffsetRect(TextBlock block, int offset)
    {
        if (!block.IsArrangeValid || !block.IsMeasureValid || !block.IsDescendantOf(AssemblyRows)) return null;
        var rect = AssemblyCharacterAt(block, offset).GetCharacterRect(LogicalDirection.Forward);
        return rect.IsEmpty ? null : block.TransformToAncestor(AssemblyRows).TransformBounds(rect);
    }

    private void DrawAssemblySpan(DrawingContext dc, TextBlock block, int offset, int length, bool bracket, bool pointer = false)
    {
        if (AssemblyOffsetRect(block, offset) is not { } left || AssemblyOffsetRect(block, offset + length) is not { } right ||
            AssemblyCellBounds(block) is not { Width: > 0 } clip) return;
        dc.PushClip(new RectangleGeometry(clip));
        var rect = new Rect(left.TopLeft, right.BottomLeft);
        dc.DrawRoundedRectangle(bracket ? CodeEditorPalette.BracketBackground : pointer ? CodeEditorPalette.Hover : CodeEditorPalette.Symbol,
            bracket ? new Pen(CodeEditorPalette.BracketBorder, 1) : null, rect, 2, 2);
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
        if (assemblyTextRange == null && assemblyCaret == null && assemblyHover.Length == 0) return;
        assemblyCaret = null;
        assemblyHover = [];
        assemblyTextRange = null;
        RefreshAssemblySelection();
    }
}

public sealed class AssemblySelectionBackground : FrameworkElement
{
    private ExeFunctionResearchView? owner;
    internal DataGridRow? Row { get; private set; }

    public AssemblySelectionBackground()
    {
        Loaded += (_, _) =>
        {
            Row = SqPackBrowser.FindAncestor<DataGridRow>(this);
            owner = SqPackBrowser.FindAncestor<ExeFunctionResearchView>(this);
            owner?.AssemblyBackgrounds.Add(this);
            owner?.RefreshAssemblySelection();
        };
        Unloaded += (_, _) =>
        {
            owner?.AssemblyBackgrounds.Remove(this);
            owner?.RefreshAssemblySelection();
            owner = null;
            Row = null;
        };
        DataContextChanged += (_, _) => owner?.RefreshAssemblySelection();
        SizeChanged += (_, _) => owner?.RefreshAssemblySelection();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Row != null) owner?.DrawAssemblyRowSelection(dc, Row);
    }
}
