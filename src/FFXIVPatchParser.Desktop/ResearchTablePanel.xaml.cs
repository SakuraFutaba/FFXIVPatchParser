using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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
    }

    private readonly Dictionary<Kind, TableState> tables = [];
    private LocalGameSource? source;
    private Kind? showing;
    private Task readTask = Task.CompletedTask;
    private CancellationTokenSource? readRequest;
    private bool changingTable;
    private bool stopping;

    internal Func<long, Task>? ExecutableOffsetRequested { get; set; }

    public ResearchTablePanel()
    {
        InitializeComponent();
        TableChoices.ItemsSource = new Choice[]
        {
            new(Kind.Opcode, "Opcode 映射"),
            new(Kind.Command, "文本指令"),
            new(Kind.PortableExecutable, "PE 文件头")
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

    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => ShowSelectedTable();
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
        showing = choice.Kind;
        readRequest?.Cancel();
        if (tables.TryGetValue(choice.Kind, out var cached))
        {
            ShowTable(cached);
            return;
        }

        ResearchGrid.ItemsSource = null;
        ResearchGrid.Columns.Clear();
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
            foreach (var column in columns) ResearchGrid.Columns.Add(column);
            if (state.Columns == null)
            {
                TableColumnSizing.Apply(ResearchGrid, table.Rows, (row, index) => (row[index], 0, false));
                state.Columns = columns;
            }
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
        if (state.Restore is { } restore)
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (showing is { } current && tables.GetValueOrDefault(current) == state) restore();
            }, DispatcherPriority.Loaded);
    }

    private static DataGridColumn[] CreateColumns(IReadOnlyList<ResearchColumn> columns)
    {
        var cellStyle = new Style(typeof(TextBlock));
        cellStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        cellStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(TextBlock.Text)) { RelativeSource = RelativeSource.Self }));
        return columns.Select((column, index) =>
        {
            var bindingPath = $"Cells[{index}]";
            return new DataGridTextColumn
            {
                Header = column.Title, Binding = new Binding(bindingPath),
                SortMemberPath = column.Numeric ? $"Numbers[{index}]" : bindingPath,
                ElementStyle = cellStyle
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
        if (ResearchGrid?.ItemsSource is not ListCollectionView rows) return;
        var query = RowSearch.Text.Trim();
        rows.Filter = query.Length == 0 ? null : item => item is ResearchRow row &&
            row.Cells.Any(value => value.Contains(query, StringComparison.OrdinalIgnoreCase));
        SetSummary(rows.Count > 0 ? "" : query.Length != 0 ? "没有匹配的数据行。"
            : ResearchGrid.ToolTip as string ?? "当前表没有数据。");
    }
}
