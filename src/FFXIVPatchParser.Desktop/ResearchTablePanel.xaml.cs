using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public partial class ResearchTablePanel : UserControl
{
    private enum Kind { Opcode, Command, PortableExecutable }
    private sealed record Choice(Kind Kind, string Title);
    private sealed record ResearchRow(IReadOnlyList<string> Cells, ulong?[] Numbers, long?[]? ExecutableOffsets);
    private sealed record TableState(ResearchTable Table, string Search, Action? Restore = null,
        SortDescription[]? Sort = null)
    {
        public DataGridColumn[]? Columns { get; set; }
        public bool ColumnWidthsInitialized { get; set; }
        public bool ShowAllLines { get; set; }
        public Dictionary<int, string> Filters { get; } = [];
    }

    private readonly Dictionary<Kind, TableState> tables = [];
    private LocalGameSource? source;
    private Kind? showing;
    private Task readTask = Task.CompletedTask;
    private CancellationTokenSource? readRequest;
    private bool changingTable;
    private bool stopping;
    private int editingColumn;

    internal Func<long, Task>? ExecutableOffsetRequested { get; set; }

    public ResearchTablePanel()
    {
        InitializeComponent();
        TableChoices.ItemsSource = new Choice[]
        {
            new(Kind.Opcode, "OpcodeMap"),
            new(Kind.Command, "AllTextCommand"),
            new(Kind.PortableExecutable, "PEHeaders")
        };
        TableChoices.SelectedIndex = 0;
    }

    internal void SetSource(LocalGameSource? next)
    {
        if (ReferenceEquals(source, next)) return;
        source = next;
        if (next != null) stopping = false;
        tables.Clear();
        readRequest?.Cancel();
        showing = null;
        ShowSelectedTable();
    }

    internal Task StopAsync()
    {
        stopping = true;
        readRequest?.Cancel();
        return readTask;
    }

    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            ShowSelectedTable();
            InitializeColumnWidths();
        }
        else
        {
            if (ColumnFilterPopup is { } popup) popup.IsOpen = false;
            if (ResearchCellPopup != null) CloseResearchCell();
        }
    }
    private void TableChanged(object sender, SelectionChangedEventArgs e) => ShowSelectedTable();

    internal WorkspaceEditorTabs? Editors { get; set; }

    internal void CloseEditor()
    {
        RememberTableView();
        showing = null;
        TableChoices.SelectedIndex = -1;
        readRequest?.Cancel();
        ResearchGrid.ItemsSource = null;
        ResearchGrid.Columns.Clear();
        ColumnFilterPopup.IsOpen = false;
        CloseResearchCell();
        ClearColumnFiltersButton.IsEnabled = false;
        FitResearchColumnsButton.IsEnabled = false;
        ResearchLinesButton.IsEnabled = false;
        RowSearch.Clear();
        RowSearch.IsEnabled = false;
        SetSummary("选择一张研究表查看数据。");
    }

    private void ShowSelectedTable()
    {
        if (stopping || !IsVisible || TableChoices?.SelectedItem is not Choice choice) return;
        if (Editors == null) { ReadSelectedTable(); return; }
        _ = Editors.OpenAsync(choice.Title, choice.Title, () =>
        {
            TableChoices.SelectedItem = choice;
            ReadSelectedTable();
            return readTask;
        });
    }

    private void ReadSelectedTable()
    {
        if (stopping || !IsVisible || TableChoices?.SelectedItem is not Choice choice || showing == choice.Kind) return;
        RememberTableView();
        ColumnFilterPopup.IsOpen = false;
        CloseResearchCell();
        showing = choice.Kind;
        readRequest?.Cancel();
        if (tables.TryGetValue(choice.Kind, out var cached))
        {
            ShowTable(cached);
            return;
        }

        ResearchGrid.ItemsSource = null;
        ResearchGrid.Columns.Clear();
        ClearColumnFiltersButton.IsEnabled = false;
        FitResearchColumnsButton.IsEnabled = false;
        ResearchLinesButton.IsEnabled = false;
        RowSearch.Clear();
        RowSearch.IsEnabled = false;
        ResearchGrid.ToolTip = null;
        if (source == null && choice.Kind != Kind.Opcode)
        {
            SetSummary("请在设置中连接游戏目录。");
            return;
        }

        SetSummary("正在读取研究数据…");
        var current = new CancellationTokenSource();
        readRequest = current;
        readTask = ReadTableAsync(readTask, choice.Kind, source, current);
    }

    private void RememberTableView()
    {
        if (showing is { } old && tables.TryGetValue(old, out var previous))
            tables[old] = previous with
            {
                Search = RowSearch.Text, Restore = TableTabs.Capture(ResearchGrid),
                Sort = ResearchGrid.Items.SortDescriptions.ToArray()
            };
    }

    private async Task ReadTableAsync(Task previous, Kind kind, LocalGameSource? game, CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            await previous;
            token.ThrowIfCancellationRequested();
            var result = await Task.Run(() => kind switch
            {
                Kind.Opcode => OpcodeResearch.Read(game, token),
                Kind.Command => game!.ReadCommandResearch(token),
                _ => game!.ReadPortableExecutableResearch(token)
            }, token);
            token.ThrowIfCancellationRequested();
            var state = new TableState(result, "");
            tables[kind] = state;
            if (showing == kind) ShowTable(state);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (showing == kind && !token.IsCancellationRequested) SetSummary("无法读取研究数据 · " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(readRequest, request)) readRequest = null;
            request.Dispose();
        }
    }

    private void ShowTable(TableState state)
    {
        changingTable = true;
        try
        {
            var table = state.Table;
            ResearchGrid.ToolTip = table.Summary.Length == 0 ? null : table.Summary;
            ResearchGrid.ItemsSource = null;
            ResearchGrid.Columns.Clear();
            var columns = state.Columns ?? CreateColumns(table.Columns);
            foreach (var column in columns)
            {
                column.SortDirection = null;
                ResearchGrid.Columns.Add(column);
            }
            state.Columns = columns;
            SetRowMode(state.ShowAllLines);
            ResearchGrid.ItemsSource = new ListCollectionView(table.Rows.Select((row, rowIndex) => new ResearchRow(row,
                table.Columns.Select((column, index) => column.Numeric ? ParseNumber(row[index]) : null).ToArray(),
                table.ExecutableOffsets?[rowIndex])).ToArray());
            var sort = state.Sort ?? (showing == Kind.Opcode
                ? [new SortDescription(columns[0].SortMemberPath, ListSortDirection.Ascending)]
                : []);
            if (sort.Length > 0)
            {
                using var refresh = ResearchGrid.Items.DeferRefresh();
                foreach (var entry in sort)
                {
                    ResearchGrid.Items.SortDescriptions.Add(entry);
                    columns.First(column => column.SortMemberPath == entry.PropertyName).SortDirection = entry.Direction;
                }
            }
            RowSearch.Text = state.Search;
            RowSearch.IsEnabled = true;
        }
        finally { changingTable = false; }
        ApplyFilter();
        FitResearchColumnsButton.IsEnabled = ResearchGrid.Columns.Count > 0;
        InitializeColumnWidths();
        if (state.Restore is { } restore)
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (showing is { } current && tables.GetValueOrDefault(current) == state) restore();
            }, DispatcherPriority.Loaded);
    }

    private void InitializeColumnWidths()
    {
        if (!IsVisible || showing is not { } kind || !tables.TryGetValue(kind, out var state) ||
            state.Columns == null || state.ColumnWidthsInitialized) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (IsVisible && showing == kind && tables.GetValueOrDefault(kind) == state && !state.ColumnWidthsInitialized)
                ResetColumnSizing();
        }, DispatcherPriority.Loaded);
    }

    private void ResetColumnSizing(object sender, RoutedEventArgs e) => ResetColumnSizing();

    private void ToggleLines(object sender, RoutedEventArgs e)
    {
        if (showing is not { } kind || !tables.TryGetValue(kind, out var state)) return;
        CloseResearchCell();
        var rows = ResearchGrid.Items.OfType<ResearchRow>().ToArray();
        var firstRow = TableColumnSizing.FirstVisibleRow(ResearchGrid, rows);
        var restore = TableColumnSizing.Capture(ResearchGrid, preserveScroll: true, preserveVerticalScroll: false);
        state.ShowAllLines = !state.ShowAllLines;
        SetRowMode(state.ShowAllLines);
        if (firstRow != null) ResearchGrid.ScrollIntoView(firstRow);
        ResetColumnSizing();
        restore();
    }

    private void SetRowMode(bool showAllLines)
    {
        ResearchLinesButton.Content = showAllLines ? "仅显示首行" : "显示完整内容";
        ResearchGrid.RowHeight = showAllLines ? double.NaN : 28;
        ResearchGrid.MinRowHeight = 28;
        VirtualizingPanel.SetScrollUnit(ResearchGrid, showAllLines ? ScrollUnit.Pixel : ScrollUnit.Item);
        var cellStyle = new Style(typeof(TextBlock));
        cellStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,
            showAllLines ? TextTrimming.None : TextTrimming.CharacterEllipsis));
        cellStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty,
            showAllLines ? TextWrapping.Wrap : TextWrapping.NoWrap));
        for (var index = 0; index < ResearchGrid.Columns.Count; index++)
        {
            var column = (DataGridTextColumn)ResearchGrid.Columns[index];
            var path = $"Cells[{index}]";
            var columnStyle = new Style(typeof(TextBlock), cellStyle);
            columnStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(path)));
            column.ElementStyle = columnStyle;
            column.Binding = TableCellPresentation.TextBinding(path, showAllLines);
        }
    }

    private void ResetColumnSizing()
    {
        if (showing is not { } kind || !tables.TryGetValue(kind, out var state)) return;
        var rows = ResearchGrid.Items.OfType<ResearchRow>().ToArray();
        TableColumnSizing.Apply(ResearchGrid, rows, (row, index) => (row.Cells[index], 0, false), viewportOnly: true,
            maximumAutoWidth: index => kind != Kind.Command ? double.PositiveInfinity : state.Table.Columns[index].Title switch
            {
                "别名" => 300,
                "用法与参数" => 520,
                _ => double.PositiveInfinity
            }, showAllLines: state.ShowAllLines);
        state.ColumnWidthsInitialized = true;
    }

    private DataGridColumn[] CreateColumns(IReadOnlyList<ResearchColumn> columns)
    {
        var heading = (DataTemplate)FindResource("SortableResearchColumnHeading");
        return columns.Select((column, index) =>
        {
            var bindingPath = $"Cells[{index}]";
            var header = new TableFilterHeader(column.Title, column.Title);
            header.Click += (_, _) => OpenColumnFilter(index, header);
            return new DataGridTextColumn
            {
                Header = header, HeaderTemplate = heading, ClipboardContentBinding = new Binding(bindingPath),
                SortMemberPath = column.Numeric ? $"Numbers[{index}]" : bindingPath,
            };
        }).ToArray();
    }

    private void SetSummary(string text)
    {
        TableSummary.Text = text;
        TableSummary.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static ulong? ParseNumber(string value)
    {
        var hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        var digits = hex ? value.AsSpan(2) : value.AsSpan();
        var style = hex ? NumberStyles.HexNumber : NumberStyles.None;
        return ulong.TryParse(digits, style, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    private void ResearchContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        CloseResearchCell();
        var element = e.OriginalSource as DependencyObject;
        while (element != null && element is not (DataGridCell or DataGrid))
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

        var addressCell = element is DataGridCell clicked
            ? new DataGridCellInfo(clicked)
            : e.CursorLeft < 0 ? ResearchGrid.CurrentCell : default;
        var column = ResearchGrid.Columns.IndexOf(addressCell.Column);
        if (ExecutableOffsetRequested == null || column < 0 ||
            addressCell.Item is not ResearchRow { ExecutableOffsets: { } offsets } || offsets[column] is not { } offset)
        {
            e.Handled = true;
            return;
        }
        ((MenuItem)ResearchGrid.ContextMenu.Items[0]).Tag = offset;
    }

    private void ResearchCellClicked(object sender, MouseButtonEventArgs e)
    {
        if (SqPackBrowser.FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject) is { } cell)
            OpenResearchCell(cell, focusValue: false);
    }

    internal void DismissCellOnOutsideClick(MouseButtonEventArgs e)
    {
        if (!ResearchCellPopup.IsOpen || ResearchCellContent.IsMouseOver) return;
        if (e.ChangedButton == MouseButton.Left &&
            SqPackBrowser.FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject)?.DataContext is ResearchRow) return;
        CloseResearchCell();
    }

    internal void CloseResearchCell()
    {
        ResearchCellPopup.IsOpen = false;
        ResearchCellPopup.PlacementTarget = null;
    }

    private void ResearchGridScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.HorizontalChange != 0 || e.VerticalChange != 0) CloseResearchCell();
    }

    private void ResearchGridKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SqPackBrowser.FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject) is { } cell)
        {
            OpenResearchCell(cell, focusValue: true);
            e.Handled = true;
        }
    }

    private void OpenResearchCell(DataGridCell cell, bool focusValue)
    {
        var index = ResearchGrid.Columns.IndexOf(cell.Column);
        if (cell.DataContext is not ResearchRow row || index < 0 || cell.Column.Header is not TableFilterHeader heading) return;
        if (ResearchCellPopup.IsOpen && ReferenceEquals(ResearchCellPopup.PlacementTarget, cell))
        {
            if (focusValue) ResearchCellText.Focus();
            else CloseResearchCell();
            return;
        }
        ColumnFilterPopup.IsOpen = false;
        ResearchCellTitle.Text = heading.Title;
        ResearchCellText.Text = row.Cells[index];
        ResearchCellText.ScrollToHome();
        CellImageLayout.Anchor(ResearchCellPopup, cell);
        ResearchCellPopup.IsOpen = true;
        if (focusValue) ResearchCellText.Focus();
    }

    internal void ResearchCellPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !ResearchCellPopup.IsOpen) return;
        var restoreFocus = ResearchCellContent.IsKeyboardFocusWithin;
        var cell = ResearchCellPopup.PlacementTarget;
        CloseResearchCell();
        if (restoreFocus) cell?.Focus();
        e.Handled = true;
    }

    private void CopyResearchCell(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetDataObject(ResearchCellText.Text, true);
            MainWindow.Notify(this, "已复制单元格内容");
        }
        catch (ExternalException ex) { MainWindow.Notify(this, "复制失败 · " + ex.Message); }
    }

    private async void OpenExecutableOffset(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: long offset } || ExecutableOffsetRequested is not { } open) return;
        try { await open(offset); }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "无法定位文件字节", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void FilterChanged(object sender, TextChangedEventArgs e)
    {
        if (!changingTable) ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (ResearchGrid?.ItemsSource is not ListCollectionView rows ||
            showing is not { } kind || !tables.TryGetValue(kind, out var state)) return;
        CloseResearchCell();
        var query = RowSearch.Text.Trim();
        var filters = state.Filters;
        var filtering = query.Length > 0 || filters.Count > 0;
        var restoreCell = TableTabs.CaptureFilteredCell(ResearchGrid, (ResearchRow row) => row);
        rows.Filter = filtering ? item => item is ResearchRow row &&
            filters.All(filter => row.Cells[filter.Key].Contains(filter.Value, StringComparison.OrdinalIgnoreCase)) &&
            (query.Length == 0 || row.Cells.Any(value => value.Contains(query, StringComparison.OrdinalIgnoreCase))) : null;
        restoreCell();
        ClearColumnFiltersButton.IsEnabled = filters.Count > 0;
        ResearchLinesButton.IsEnabled = rows.Count > 0;
        for (var index = 0; index < ResearchGrid.Columns.Count; index++)
            ((TableFilterHeader)ResearchGrid.Columns[index].Header).SetFilter(filters.GetValueOrDefault(index));
        SetSummary(rows.Count > 0 ? "" : filtering ? "没有匹配的数据行。"
            : ResearchGrid.ToolTip as string ?? "当前表没有数据。");
    }

    private void OpenColumnFilter(int index, TableFilterHeader header)
    {
        if (showing is not { } kind || !tables.TryGetValue(kind, out var state)) return;
        CloseResearchCell();
        ColumnFilterPopup.IsOpen = false;
        editingColumn = index;
        ColumnFilterTitle.Text = $"{header.Title} · 筛选";
        ColumnFilterInput.Text = state.Filters.GetValueOrDefault(editingColumn, "");
        ColumnFilterPopup.PlacementTarget = header;
        ColumnFilterPopup.IsOpen = true;
        ColumnFilterInput.Focus();
        ColumnFilterInput.SelectAll();
    }

    private void ColumnFilterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Escape or Key.Enter)) return;
        e.Handled = true;
        ColumnFilterPopup.IsOpen = false;
    }

    private void ColumnFilterChanged(object sender, TextChangedEventArgs e)
    {
        if (ColumnFilterPopup?.IsOpen == true) SetColumnFilter(ColumnFilterInput.Text);
    }
    private void HideColumn(object sender, RoutedEventArgs e) => TableColumnSizing.HideColumn(ColumnFilterPopup);

    private void SetColumnFilter(string value)
    {
        if (showing is not { } kind || !tables.TryGetValue(kind, out var state)) return;
        var term = value.Trim();
        if (term.Length == 0) state.Filters.Remove(editingColumn);
        else state.Filters[editingColumn] = term;
        ApplyFilter();
    }

    private void ClearColumnFilters(object sender, RoutedEventArgs e)
    {
        if (showing is not { } kind || !tables.TryGetValue(kind, out var state)) return;
        state.Filters.Clear();
        ColumnFilterPopup.IsOpen = false;
        ApplyFilter();
    }
}
