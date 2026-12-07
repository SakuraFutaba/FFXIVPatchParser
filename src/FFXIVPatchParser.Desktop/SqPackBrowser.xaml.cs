using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public enum SqPackPage { Tables, Images, Models, Audio, PatchImages, PatchModels, PatchAudio, Maps, Files, Code }

public partial class SqPackBrowser : UserControl
{
    private const int IconsPerPage = 24;
    private static string PathSetting => Path.Combine(Workspace.Temp, "ui", "sqpack-path.txt");

    private LocalGameSource? game;
    private CancellationTokenSource? operation;
    private SqPackPage? workPage;
    private (string Message, bool Error) connectionStatus;
    private readonly Dictionary<SqPackPage, (string Message, bool Error)> pageStatuses = new();
    private Task? autoConnectTask, runningWork;
    private DispatcherOperation? cataloguePreload;
    private Task? localCatalogueStop;
    private string? autoConnectFailure;
    private bool patchWork, initialized, closing;
    private SqPackPage currentPage = SqPackPage.Tables;
    private bool showCharacterPreview;
    private string? selectedTable;
    private IReadOnlyList<PathTreeNode>? unfilteredTableTree;
    private TablePage? tablePage;
    private int editingColumn;
    private CancellationTokenSource? liveTableFilter;
    private Task liveTableFilterTask = Task.CompletedTask;
    private (LocalGameSource Source, LocalTableSession Session, string Name, Dictionary<int, string> Terms)? pendingLiveFilters;
    private bool showAllTableLines;
    private readonly Dictionary<int, string> columnFilters = new();
    private SheetCell? selectedCell;
    private IReadOnlyList<string>? texturePaths;
    private CancellationTokenSource? textureSearchCancellation;
    private PathTreeNode? galleryDirectory;
    private string[] galleryPaths = [];
    private int iconPage;
    private CancellationTokenSource? thumbnailCancellation;
    private Task thumbnailTask = Task.CompletedTask;
    private LoadedPatch? patch;
    private string[] patchArchives = [];
    private IReadOnlyList<PatchImageEntry> patchImages = [];

    public SqPackBrowser()
    {
        InitializeComponent();
        InitializeEditors();
        InitializeClientTypeNavigation();
        ResearchTablesPanel.ExecutableOffsetRequested = OpenGameExecutableAtAsync;
        GameFunctionsDirectoryHost.Content = GameFunctionsView.FunctionDirectory;
        GameSignaturesDirectoryHost.Content = GameFunctionsView.SignatureDirectory;
        GameFunctionsView.FunctionChosen += () =>
        {
            ChooseCodeMode(LocalCodeMode.Symbols);
            _ = OpenFunctionExecutableAsync();
        };
        GameFunctionsView.SignatureChosen += () =>
        {
            ChooseCodeMode(LocalCodeMode.Signatures);
            _ = OpenFunctionExecutableAsync();
        };
        GameFunctionsView.NavigateRequested += (_, e) => ShowGameExecutableBytes(e.FileOffset);
        GameFunctionsView.CppDocumentRequested += async (function, anchor, name, focus) => await OpenExecutableCppAsync(function, anchor, name, focus);
        GameFunctionsView.ImageDocumentRequested += async (address, offset) =>
        {
            if (physicalFile is { } path) await ShowExecutableAddressAsync(path, address, offset);
        };
        GameFunctionsView.AssemblyDeclarationRequested += async function =>
        {
            if (physicalFile is { } path) await ShowExecutableAddressAsync(path, function, functionDeclaration: true);
        };
        GameFunctionsView.CompareDocumentRequested += async (function, name) => await OpenExecutableDiffAsync(function, name);
        GameFunctionsView.RestoreCodeHistoryRequested += RestoreCodeHistoryAsync;
        GameFunctionsView.GameDataNavigateRequested += async (_, e) => await OpenFunctionGameDataAsync(e.Sheet, e.RowId);
        GameFunctionsView.TableNavigateRequested += async (_, reference) => await OpenFunctionTableAsync(reference);
        FileMapPreview.ShowMapBrowser(false);
        FileTree.FileSelected += OpenFileFromTree;
        LocalIconBrowser.TextureRequested += ShowTextureAsync;
        initialized = true;
        ResetPatchMedia();
        UpdateControls();
        SetConnectionStatus("请在设置中连接游戏目录。");
    }

    public event Action<SqPackPage>? PageRequested;
    public event Action? MediaControlsChanged;
    public event Action? GameVersionChanged;

    public static string? RememberedGamePath()
    {
        var configured = Environment.GetEnvironmentVariable("FFXIV_GAME_PATH");
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        return File.Exists(PathSetting) ? File.ReadAllText(PathSetting).Trim() : null;
    }

    public string? ConnectedGamePath => game?.SqPackPath;
    internal LocalGameSource? ConnectedGame => game;
    public string GameVersionLabel { get; private set; } = "未连接";
    public string ConnectionStatus => connectionStatus.Message;
    public bool HasConnectionError => connectionStatus.Error;

    public void ShowPage(SqPackPage page)
    {
        CloseTablePopups();
        if (currentPage == SqPackPage.Files && page != SqPackPage.Files) SuspendFilePreview();
        var openingFiles = page == SqPackPage.Files && (currentPage != SqPackPage.Files || filePreviewSuspended);
        var switchingTableSession = (currentPage == SqPackPage.Files) != (page == SqPackPage.Files);
        if (switchingTableSession) SaveTableSession();
        currentPage = page;
        EditorTabsChanged?.Invoke();
        UpdateFileSystemTab();
        UpdateFileLayout(page == SqPackPage.Files);
        if (switchingTableSession) RestoreTableSession();
        if (openingFiles && !showGameDirectory) ResumeFilePreview();
        UpdateVisiblePanels();
        StartImageCatalogIfVisible();
        DisplayBrowserStatus();
        MediaControlsChanged?.Invoke();
    }

    internal void ShowModelMode(ModelCatalogueMode mode)
    {
        var character = mode == ModelCatalogueMode.Character;
        if (showCharacterPreview == character) return;
        showCharacterPreview = character;
        EditorTabsChanged?.Invoke();
        UpdateVisiblePanels();
    }

    internal bool IsCharacterModelMode => showCharacterPreview;

    public void SetPatch(LoadedPatch? loaded, string[] archivePaths)
    {
        if (patchWork) operation?.Cancel();
        patchCatalogueCancellation?.Cancel();
        ClearEditorGroups(patchOnly: true);
        patch = loaded;
        patchArchives = archivePaths.ToArray();
        pageStatuses.Remove(SqPackPage.PatchImages);
        pageStatuses.Remove(SqPackPage.PatchModels);
        pageStatuses.Remove(SqPackPage.PatchAudio);
        ResetPatchImages();
        ResetPatchMedia();
        StartPatchCatalogue();
    }

    private async void BrowserLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= BrowserLoaded;
        if (Window.GetWindow(this) is { } window)
        {
            window.Closed += BrowserClosed;
            window.PreviewMouseDown += DismissTableCellOnOutsideClick;
            window.PreviewMouseDown += (_, e) => ResearchTablesPanel.DismissCellOnOutsideClick(e);
            window.PreviewKeyDown += CellPopupKeyDown;
            window.PreviewKeyDown += ResearchTablesPanel.ResearchCellPopupKeyDown;
            window.Deactivated += (_, _) => CloseTableCellDetails();
            window.LocationChanged += (_, _) => CloseTableCellDetails();
            window.SizeChanged += (_, _) => CloseTableCellDetails();
        }
        await AutoConnect();
    }

    private async void BrowserVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!initialized) return;
        if (IsVisible) await AutoConnect();
        else CloseTablePopups();
    }

    private void CloseTablePopups()
    {
        TableFilterPopup.IsOpen = false;
        CloseTableCellDetails();
    }

    private void CloseTableCellDetails()
    {
        CloseTableCell();
        ResearchTablesPanel.CloseResearchCell();
    }

    private Task AutoConnect()
    {
        if (closing || game != null) return Task.CompletedTask;
        return autoConnectTask ??= ConnectRememberedGame();
    }

    private async Task ConnectRememberedGame()
    {
        string? path;
        try
        {
            path = RememberedGamePath();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            autoConnectFailure = "读取上次目录失败：" + ex.Message;
            SetConnectionStatus(autoConnectFailure, true);
            return;
        }
        if (runningWork is { } pending) await pending;
        if (!string.IsNullOrWhiteSpace(path) && game == null && !closing)
        {
            await ConnectGame(path, remember: false);
            if (game == null) autoConnectFailure = ConnectionStatus;
        }
    }

    private async Task<bool> EnsureGameForNavigation()
    {
        await AutoConnect();
        if (runningWork is { } pending) await pending;
        if (closing) return false;
        if (game != null) return true;
        SetStatus(autoConnectFailure ?? "请先选择包含 sqpack 的本地游戏目录。", true);
        return false;
    }

    private async void BrowserClosed(object? sender, EventArgs e)
    {
        closing = true;
        liveTableFilter?.Cancel();
        await liveTableFilterTask;
        FileTree.SetPathCoverageAvailable(false);
        operation?.Cancel();
        patchCatalogueCancellation?.Cancel();
        textureSearchCancellation?.Cancel();
        await StopFileWorkAsync();
        await StopLocalCatalogueWorkAsync();
        await StopTablePresentation();
        await StopThumbnails();
        await patchCatalogueTask;
        if (operation == null) DisposeGame();
    }

    private void DisposeGame()
    {
        var source = game;
        game = null;
        ClearEditorGroups(patchOnly: false);
        ResetGameTree();
        if (!closing) SetMediaSource(null);
        source?.Dispose();
    }

    private LocalGameSource? benchmarkTableLabels;

    public async Task ConnectGame(string path, bool remember = true, bool benchmark = false, LocalGameSource? benchmarkLabels = null)
    {
        if (runningWork is { } pending) await pending;
        await Work("正在读取 SqPack 目录…", async token =>
        {
            imageCatalogCancellation?.Cancel();
            await StopFileWorkAsync();
            await LocalMapsPanel.StopPreviewLoadingAsync();
            await StopTablePresentation();
            await StopThumbnails();
            var (source, tables) = await Task.Run(() => LoadLocalSource(path, token), token);
            try
            {
                patchCatalogueCancellation?.Cancel();
                await patchCatalogueTask;
                token.ThrowIfCancellationRequested();
                await StopLocalCatalogueWorkAsync();
                if (closing) throw new OperationCanceledException(token);
            }
            catch
            {
                source.Dispose();
                throw;
            }
            DisposeGame();
            game = source;
            benchmarkResourceMode = benchmark;
            benchmarkTableLabels = benchmark ? benchmarkLabels : null;
            ResetGameTree();
            localCatalogueStop = null;
            unfilteredTableTree = tables;
            pageStatuses.Clear();
            ResetFilePreview();
            FileTree.SetSource(source);
            SetMediaSource(source);
            tableIconCache.Clear();
            ResetTableRelations();
            GameVersionLabel = benchmark ? "8.0 Benchmark" : GetGameVersionLabel(source);
            GameVersionChanged?.Invoke();
            ClearTableSessions();
            PathTreeView.Reset(TablesList);
            ApplyTableSearch();
            ResetLocalImages();
            ResetPatchImages();
            ResetPatchMedia();
            ScheduleLocalCataloguePreload(source);
            if (remember)
            {
                try
                {
                    await SavePath(source.SqPackPath, token);
                }
                catch (IOException ex) { return "已连接；保存目录失败：" + ex.Message; }
                catch (UnauthorizedAccessException ex) { return "已连接；保存目录失败：" + ex.Message; }
            }
            return $"已连接 SqPack · {source.SheetNames.Count:N0} 张表";
        }, connectionWork: true);
        StartPatchCatalogue();
        if (game != null && physicalFile == null) await OpenFunctionExecutableAsync();
    }

    private static (LocalGameSource Source, IReadOnlyList<PathTreeNode> Tables) LoadLocalSource(string path, CancellationToken token)
    {
        var source = new LocalGameSource(path);
        try { return (source, PathTree.Build(source.SheetNames, name => name, token: token)); }
        catch { source.Dispose(); throw; }
    }

    private void ScheduleLocalCataloguePreload(LocalGameSource source)
    {
        cataloguePreload = Dispatcher.InvokeAsync(() =>
        {
            if (closing || localCatalogueStop != null || !ReferenceEquals(game, source)) return;
            _ = LocalMapsPanel.PreloadCatalogueAsync();
            _ = LocalModelsPanel.PreloadCatalogueAsync();
            _ = PreloadImageCatalogueAsync();
            LocalAudioPanel.PreloadCatalogue();
            LocalIconBrowser.PreloadCatalogue();
            LocalUldBrowser.PreloadCatalogue();
        }, DispatcherPriority.Background);
    }

    private Task StopLocalCatalogueWorkAsync() => localCatalogueStop ??= StopLocalCatalogueWork();

    private Task StopLocalCatalogueWork()
    {
        cataloguePreload?.Abort();
        cataloguePreload = null;
        var work = Task.WhenAll(StopImageCatalogueAsync(), LocalModelsPanel.StopCatalogueAsync(), LocalMapsPanel.StopLoadingAsync(),
            LocalAudioPanel.StopCatalogueAsync(), LocalIconBrowser.StopAsync(), LocalUldBrowser.StopAsync(), ResearchTablesPanel.StopAsync(),
            GameFunctionsView.StopAsync(), typeSourceLoad);
        SetMediaSource(null);
        return work;
    }

    private static async Task SavePath(string sqPackPath, CancellationToken token)
    {
        var setting = PathSetting;
        Directory.CreateDirectory(Path.GetDirectoryName(setting)!);
        var partial = setting + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            await File.WriteAllTextAsync(partial, sqPackPath, token);
            token.ThrowIfCancellationRequested();
            File.Move(partial, setting, overwrite: true);
        }
        finally { File.Delete(partial); }
    }

    private static string GetGameVersionLabel(LocalGameSource source)
    {
        try
        {
            if (source.GameVersion is { Length: > 0 } version) return version;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return "版本未知";
    }

    private Task Work(string message, Func<CancellationToken, Task<string>> action, bool forPatch = false, bool connectionWork = false)
    {
        if (operation != null || closing) return Task.CompletedTask;
        return runningWork = RunWork(message, action, forPatch, connectionWork ? null : currentPage);
    }

    private async Task RunWork(string message, Func<CancellationToken, Task<string>> action, bool forPatch, SqPackPage? page)
    {
        using var current = new CancellationTokenSource();
        operation = current;
        workPage = page;
        patchWork = forPatch;
        CloseTablePopups();
        UpdateControls();
        SetWorkStatus(page, message);
        try
        {
            liveTableFilter?.Cancel();
            await liveTableFilterTask;
            var result = await action(current.Token);
            current.Token.ThrowIfCancellationRequested();
            SetWorkStatus(page, result);
        }
        catch (OperationCanceledException) { if (!closing) SetWorkStatus(page, "已取消"); }
        catch (Exception ex) { if (!closing) SetWorkStatus(page, "读取失败：" + ex.Message, true); }
        finally
        {
            operation = null;
            workPage = null;
            patchWork = false;
            if (closing)
            {
                await StopFileWorkAsync();
                await StopLocalCatalogueWorkAsync();
                await StopTablePresentation();
                await StopThumbnails();
                await patchCatalogueTask;
                DisposeGame();
            }
            else
            {
                UpdateControls();
                StartPatchCatalogue();
            }
        }
    }

    private void UpdateControls()
    {
        var idle = operation == null;
        FileTree.SetPathCoverageAvailable(!closing && (idle || workPage != null));
        TablesPanel.IsEnabled = game != null && (idle || localTableTabs.Opening != null);
        TableToolbar.IsEnabled = TableGrid.IsEnabled = idle;
        LocalImagesPanel.IsEnabled = FileTexturePreview.IsEnabled = idle && game != null;
        LocalModelsPanel.IsEnabled = FileModelPreview.IsEnabled = idle && game != null;
        LocalCharacterPanel.IsEnabled = idle && game != null;
        LocalAudioPanel.IsEnabled = FileAudioPreview.IsEnabled = idle && game != null;
        PatchImagesPanel.IsEnabled = PatchModelsPanel.IsEnabled = PatchAudioPanel.IsEnabled = idle;
        DisplayBrowserStatus();
        MediaControlsChanged?.Invoke();
    }

    private IProgress<string> WorkProgress(CancellationToken token)
    {
        var page = workPage;
        return new Progress<string>(message =>
        {
            if (operation?.Token == token && !token.IsCancellationRequested) SetWorkStatus(page, message);
        });
    }

    private void SetWorkStatus(SqPackPage? page, string message, bool error = false)
    {
        if (page is { } selected) pageStatuses[selected] = (message, error);
        else connectionStatus = (message, error);
        DisplayBrowserStatus();
    }

    private void SetStatus(string message, bool error = false) => SetWorkStatus(currentPage, message, error);
    private void SetConnectionStatus(string message, bool error = false) => SetWorkStatus(null, message, error);

    private void DisplayBrowserStatus()
    {
        var busy = operation != null && (workPage == null || workPage == currentPage);
        var fallback = game == null || (busy && workPage == null) ? connectionStatus : ("", false);
        var (message, error) = busy && workPage == null ? fallback : pageStatuses.GetValueOrDefault(currentPage, fallback);
        BrowserStatus.Text = message;
        BrowserStatus.Foreground = error ? Brushes.Firebrick : (Brush)FindResource("Muted");
        CancelBrowserButton.Visibility = BrowserProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BrowserStatusBar.Visibility = busy || error ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CancelBrowser(object sender, RoutedEventArgs e) => operation?.Cancel();

    private void FilterTables(object sender, TextChangedEventArgs e)
    {
        if (initialized) ApplyTableSearch();
    }

    private void ApplyTableSearch()
    {
        var names = game?.SheetNames ?? [];
        var query = TableSearch.Text;
        var tree = string.IsNullOrWhiteSpace(query) && unfilteredTableTree != null ? unfilteredTableTree
            : PathTree.Build(names, name => name, query);
        PathTreeView.SetItems(TablesList, tree, query);
    }

    private async void TableSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (PathTreeView.IsRestoringSelection(TablesList) || localTableTabs.Opening != null ||
            e.NewValue is not PathTreeNode { Payload: string name } || name == selectedTable) return;
        await OpenLocalTableAsync(name);
    }

    private void ResetTable()
    {
        columnFilters.Clear();
        showAllTableLines = false;
        ResetRows();
    }

    private void ResetRows()
    {
        tablePresentationCancellation?.Cancel();
        pendingTableView = null;
        CloseTablePopups();
        tablePage = null;
        RenderTable();
    }

    private async Task ReadRows(Action? restoreWidths = null)
    {
        if (game is not { } source || selectedTable is not { } name) return;
        var filters = columnFilters.ToArray();
        var session = TableSession;
        await Work($"正在读取 {name}…", async token =>
        {
            tablePresentationCancellation?.Cancel();
            pendingTableView = null;
            var result = await ReadTablePage(source, name, filters, token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(game, source)) return "";
            if (session != TableSession)
            {
                if (session.Tabs.State(name) is { } state)
                    session.Tabs[name] = state with
                    {
                        Page = result,
                        Restore = () => { state.Restore(); restoreWidths?.Invoke(); }
                    };
                return $"已读取 {name}";
            }
            if (selectedTable != name) return "";
            tablePage = result;
            RenderTable();
            restoreWidths?.Invoke();
            QueueTablePresentation();
            return result.Rows.Count == 0 ? (filters.Length == 0 ? "表中没有数据行" : "整张表中没有匹配行") : $"已读取 {name}";
        });
    }

    private async Task<TablePage> ReadTablePage(LocalGameSource source, string name,
        KeyValuePair<int, string>[] filters, CancellationToken token)
    {
        var full = selectedTable == name ? tablePage?.Full : null;
        var previousColumns = tableColumns.GetValueOrDefault(name);
        return await Task.Run(() =>
        {
            if (full == null)
            {
                full = source.ReadWholeSheet(name, token);
                if (benchmarkTableLabels is { } labels && name is "Action" or "Status" or "Trait")
                {
                    int icon = name == "Trait" ? 1 : 2;
                    if (full.Columns.Count > icon && CellPresentation.IsString(full.Columns[0]) && full.Columns[icon].Type is "UInt16" or "UInt32" or "Int32")
                    {
                        var displayRows = new Dictionary<RowKey, SheetCell[]>(full.Rows.Count);
                        foreach (var (key, rawCells) in full.Rows)
                        {
                            token.ThrowIfCancellationRequested();
                            var cells = rawCells;
                            if (labels.ReadBenchmarkPresentation(name, key.RowId) is { } presentation)
                            {
                                cells = (SheetCell[])rawCells.Clone();
                                if (presentation.Name.Length != 0) cells[0] = cells[0] with { Display = presentation.Name };
                                if (presentation.Icon != 0) cells[icon] = cells[icon] with { Display = presentation.Icon.ToString() };
                            }
                            displayRows.Add(key, cells);
                        }
                        full = full with { Rows = displayRows };
                    }
                }
            }
            var raw = new SheetData(full.Columns, full.Rows);
            if (filters.Length > 0)
            {
                var matches = new Dictionary<RowKey, SheetCell[]>();
                foreach (var (key, cells) in full.Rows)
                {
                    token.ThrowIfCancellationRequested();
                    if (filters.All(filter => (filter.Key < 0 ? key.ToString() : cells[filter.Key].Display)
                        .Contains(filter.Value, StringComparison.OrdinalIgnoreCase))) matches.Add(key, cells);
                }
                raw = new(raw.Columns, matches);
            }
            var rows = raw.Rows.Select(pair => new TableRow(pair.Key, pair.Value)).ToArray();
            return new TablePage(previousColumns ?? raw.Columns, rows, full.Language, full, raw);
        }, token);
    }

    private void RenderTable(bool scrollToFirst = true, bool resetWidths = false, bool preserveVerticalScroll = true)
    {
        var restore = TableColumnSizing.Capture(TableGrid, !scrollToFirst, preserveWidths: !resetWidths, preserveVerticalScroll: preserveVerticalScroll);
        tableIconCancellation?.Cancel();
        CloseTableCell();
        TableGrid.ItemsSource = null;
        TableGrid.FrozenColumnCount = 0;
        TableGrid.Columns.Clear();
        FitTableColumnsButton.IsEnabled = tablePage != null;
        ShowAllTableLinesButton.IsEnabled = tablePage != null;
        ShowAllTableLinesButton.Content = showAllTableLines ? "仅显示首行" : "显示完整内容";
        TableGrid.MinRowHeight = 34;
        TableGrid.RowHeight = showAllTableLines ? double.NaN : 34;
        VirtualizingPanel.SetScrollUnit(TableGrid, showAllTableLines ? ScrollUnit.Pixel : ScrollUnit.Item);
        ClearTableFiltersButton.IsEnabled = columnFilters.Count != 0;
        TableInfo.Text = selectedTable == null ? "选择一张表查看完整内容" : "";
        TableGrid.ToolTip = null;
        if (tablePage is not { } page) return;
        if (page.Rows.Count == 0) TableInfo.Text = columnFilters.Count == 0 ? "当前表没有数据。" : "没有匹配的数据行。";
        var language = page.Language == "ChineseSimplified" ? "简体中文" : "无语言";
        TableGrid.ToolTip = $"{selectedTable} · {language} · {(showRelations ? "关联" : "Raw")}" +
            (columnFilters.Count == 0 ? "" : $" · {columnFilters.Count} 个筛选");
        AddTableColumn(-1, "Row ID", "行号或 行号.子行号", "Key");
        for (var i = 0; i < page.Columns.Count; i++)
        {
            var column = page.Columns[i];
            var iconOnly = IconOnlyColumn(page, i);
            var hasIcons = iconOnly || page.PreviewColumns.Contains(i);
            var hasLinks = page.LinkColumns.Contains(i);
            AddTableColumn(i, column.Name, TableColumnDetail(column, page.Raw.Columns[i]), $"GridValues[{i}]",
                hasIcons, iconOnly, hasLinks);
        }
        TableGrid.FrozenColumnCount = 1;
        // 首次显示先用首屏样本确定像素列宽，避免 WPF 在 SizeToHeader 下先布局整张宽表。
        if (scrollToFirst) ApplyTableColumnSizing(page);
        TableGrid.ItemsSource = page.Rows;
        if (!scrollToFirst) ApplyTableColumnSizing(page);
        restore();
        if (scrollToFirst && page.Rows.Count > 0) TableGrid.ScrollIntoView(page.Rows[0]);
        QueueTableIconPreviews();
    }

    private static string TableColumnDetail(SheetColumn column, SheetColumn raw)
        => $"{(column.Name == raw.Name ? raw.Name : $"{column.Name} · {raw.Name}")} · {column.Type} · 偏移 {column.Offset}";

    private TableFilterHeader CreateTableHeader(int index, string name, string detail)
    {
        var header = new TableFilterHeader(name, detail);
        header.SetFilter(columnFilters.GetValueOrDefault(index));
        header.Click += (_, _) => OpenTableFilter(index, name, header);
        return header;
    }

    private void AddTableColumn(int index, string name, string detail, string binding, bool hasIcons = false, bool iconOnly = false, bool hasLinks = false)
    {
        var column = hasIcons
            ? (DataGridColumn)new DataGridTemplateColumn { CellTemplate = TableIconTemplate(index, binding, !iconOnly, hasLinks) }
            : new DataGridTextColumn
            {
                Binding = TableCellPresentation.TextBinding(binding, showAllTableLines),
                ElementStyle = TableValueStyle(index, hasLinks)
            };
        column.ClipboardContentBinding = new Binding(binding);
        column.Header = CreateTableHeader(index, name, detail);
        column.Width = DataGridLength.SizeToHeader;
        TableGrid.Columns.Add(column);
    }

    private void OpenTableFilter(int index, string name, Button anchor)
    {
        CloseTableCell();
        TableFilterPopup.IsOpen = false;
        editingColumn = index;
        TableFilterTitle.Text = $"{name} · 筛选";
        TableFilterInput.Text = LatestTableFilterTerms().GetValueOrDefault(index, "");
        TableFilterPopup.PlacementTarget = TableGrid;
        TableFilterPopup.PlacementRectangle = new Rect(anchor.TranslatePoint(new Point(), TableGrid), anchor.RenderSize);
        TableFilterPopup.IsOpen = true;
        TableFilterInput.Focus();
        TableFilterInput.SelectAll();
    }

    private void TableFilterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Escape or Key.Enter)) return;
        e.Handled = true;
        TableFilterPopup.IsOpen = false;
    }

    private Dictionary<int, string> LatestTableFilterTerms() =>
        pendingLiveFilters is { } pending && ReferenceEquals(pending.Source, game) &&
        pending.Session == TableSession && pending.Name == selectedTable ? pending.Terms : columnFilters;

    private void TableFilterChanged(object sender, TextChangedEventArgs e)
    {
        if (TableFilterPopup?.IsOpen != true || selectedTable == null || game == null) return;
        liveTableFilter?.Cancel();
        var request = new CancellationTokenSource();
        liveTableFilter = request;
        var filters = LatestTableFilterTerms().ToDictionary();
        var term = TableFilterInput.Text.Trim();
        if (term.Length == 0) filters.Remove(editingColumn);
        else filters[editingColumn] = term;
        pendingLiveFilters = (game, TableSession, selectedTable, filters);
        liveTableFilterTask = RefreshTableFilter(liveTableFilterTask, request, game, TableSession, selectedTable, filters);
    }

    private async Task RefreshTableFilter(Task previous, CancellationTokenSource request, LocalGameSource source,
        LocalTableSession session, string name, Dictionary<int, string> filters)
    {
        try
        {
            var token = request.Token;
            await Task.Delay(160, token);
            await previous;
            token.ThrowIfCancellationRequested();
            if (operation != null || !ReferenceEquals(source, game) || session != TableSession || selectedTable != name) return;
            if (filters.Count == columnFilters.Count && filters.All(pair => columnFilters.GetValueOrDefault(pair.Key) == pair.Value)) return;
            var result = await ReadTablePage(source, name, filters.ToArray(), token);
            token.ThrowIfCancellationRequested();
            if (operation != null || !ReferenceEquals(source, game) || session != TableSession || selectedTable != name) return;

            tablePresentationCancellation?.Cancel();
            pendingTableView = null;
            columnFilters.Clear();
            foreach (var pair in filters) columnFilters.Add(pair.Key, pair.Value);
            var restoreWidths = TableColumnSizing.Capture(TableGrid, preserveScroll: false);
            var restoreCell = TableTabs.CaptureFilteredCell(TableGrid, (TableRow row) => row.Id);
            tablePage = result;
            RenderTable();
            restoreWidths();
            restoreCell();
            QueueTablePresentation();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (!closing) SetStatus("筛选表格失败：" + ex.Message, true); }
        finally
        {
            if (ReferenceEquals(liveTableFilter, request))
            {
                liveTableFilter = null;
                pendingLiveFilters = null;
            }
            request.Dispose();
        }
    }

    private void HideTableColumn(object sender, RoutedEventArgs e)
    {
        TableFilterPopup.IsOpen = false;
        var index = editingColumn + 1;
        if (index >= 0 && index < TableGrid.Columns.Count) TableGrid.Columns[index].Width = new DataGridLength(0);
    }

    private async void ClearTableFilters(object sender, RoutedEventArgs e)
    {
        liveTableFilter?.Cancel();
        columnFilters.Clear();
        await ReloadTableFilters();
    }

    private async Task ReloadTableFilters()
    {
        var restoreWidths = TableColumnSizing.Capture(TableGrid, preserveScroll: false);
        var restoreCell = TableTabs.CaptureFilteredCell(TableGrid, (TableRow row) => row.Id);
        await ReadRows(() => { restoreWidths(); restoreCell(); });
    }

    private async void TableCellClicked(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject) is { } cell) await OpenCell(cell);
    }

    private async void TableGridKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject) is { } cell)
        {
            e.Handled = true;
            await OpenCell(cell, focusValue: true);
        }
        else if (CellPopup.IsOpen) CloseTableCell();
    }

    internal static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null)
        {
            if (current is T result) return result;
            current = current is FrameworkContentElement content ? content.Parent : VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private async Task OpenCell(DataGridCell cell, bool focusValue = false)
    {
        if (CellPopup.IsOpen && ReferenceEquals(CellPopup.PlacementTarget, cell))
        {
            if (focusValue) CellText.Focus();
            else CloseTableCell();
            return;
        }
        CloseTableCell();
        if (cell.DataContext is not TableRow row || tablePage is not { } page) return;
        var index = cell.Column.DisplayIndex == 0 ? -1 : cell.Column.DisplayIndex - 1;
        selectedCell = index < 0 ? new SheetCell(row.Key, row.Key) : row.Cells[index];
        CellTitle.Text = index < 0 ? "Row ID" : $"{page.Columns[index].Name} · Row {row.Key}";
        RawCellToggle.Visibility = selectedCell.Display == selectedCell.Canonical ? Visibility.Collapsed : Visibility.Visible;
        RawCellToggle.IsChecked = false;
        CellText.Text = selectedCell.Display;
        CellText.ScrollToHome();
        CellImageLayout.Anchor(CellPopup, cell);
        CellPopup.IsOpen = true;
        if (focusValue) CellText.Focus();
        if (index >= 0) await ShowCellRelation(row.Id, index, page.Raw, row.Related?[index]?.Relation);
    }

    private void ToggleRawCell(object sender, RoutedEventArgs e)
    {
        if (selectedCell != null) CellText.Text = RawCellToggle.IsChecked == true ? selectedCell.Canonical : selectedCell.Display;
    }
    private void CellPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !CellPopup.IsOpen) return;
        var restoreFocus = TableCellContent.IsKeyboardFocusWithin;
        var cell = CellPopup.PlacementTarget;
        CloseTableCell();
        if (restoreFocus) cell?.Focus();
        e.Handled = true;
    }

    private void DismissTableCellOnOutsideClick(object sender, MouseButtonEventArgs e)
    {
        if (!CellPopup.IsOpen || TableCellContent.IsMouseOver) return;
        if (e.ChangedButton == MouseButton.Left &&
            FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject)?.DataContext is TableRow) return;
        CloseTableCell();
    }

    private void TableGridScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.HorizontalChange != 0 || e.VerticalChange != 0) CloseTableCell();
        if (e.VerticalChange != 0) ScheduleVisibleTableRelations();
    }

    private void TableGridLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (pendingTableView != null) Dispatcher.BeginInvoke(DispatcherPriority.Background, ApplyTablePresentation);
    }
    private void CopyCell(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetDataObject(CellText.Text, true);
            MainWindow.Notify(this, "已复制单元格内容");
        }
        catch (ExternalException ex) { MainWindow.Notify(this, "复制失败 · " + ex.Message); }
    }

    private void ResetLocalImages()
    {
        imageCatalogCancellation?.Cancel();
        textureSearchCancellation?.Cancel();
        texturePaths = null;
        pendingTextureReveal = null;
        IconSearch.Clear();
        galleryDirectory = null;
        galleryPaths = [];
        iconPage = 0;
        PathTreeView.Reset(TextureTree);
        ShowTextureTree([], "");
        RenderIconPage();
        TexturePath.Clear();
        CurrentTexturePath = null;
        LocalTexturePreview.SetImage(null);
        StartImageCatalogIfVisible();
    }

    private async void FilterIcons(object sender, TextChangedEventArgs e) => await ApplyIconFilterAsync(debounce: true);

    private async Task ApplyIconFilterAsync(bool debounce)
    {
        if (!initialized || closing || texturePaths is not { } paths) return;
        textureSearchCancellation?.Cancel();
        using var current = new CancellationTokenSource();
        textureSearchCancellation = current;
        var token = current.Token;
        var query = IconSearch.Text;
        try
        {
            if (debounce) await Task.Delay(180, token);
            var tree = await Task.Run(() => PathTree.Build(paths, path => path, query, token: token), token);
            token.ThrowIfCancellationRequested();
            ShowTextureTree(tree, query);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!closing) SetStatus("筛选图片失败：" + ex.Message, true); }
        finally
        {
            if (textureSearchCancellation == current) textureSearchCancellation = null;
        }
    }

    private void ShowTextureTree(IReadOnlyList<PathTreeNode> tree, string query)
    {
        PathTreeView.SetItems(TextureTree, tree, query, path => path is "ui" or "ui/icon");
        if (galleryDirectory != null && PathTree.FindDirectory(tree, galleryDirectory.FullPath) is { } directory)
        {
            galleryDirectory = directory;
            LoadGalleryDirectory(preservePage: true);
        }
        TryRevealTexturePath();
    }

    private async void TextureTreeSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (PathTreeView.IsRestoringSelection(TextureTree) || e.NewValue is not PathTreeNode node) return;
        pendingTextureReveal = null;
        if (node.IsDirectory)
        {
            if (galleryDirectory?.FullPath != node.FullPath) iconPage = 0;
            galleryDirectory = node;
            if (IconGallery.IsExpanded) LoadGalleryDirectory();
        }
        else if (node.Payload is string path)
        {
            TexturePath.Text = path;
            await ShowLocalTexture(path);
        }
    }

    private void LoadGalleryDirectory(bool preservePage = false)
    {
        if (!IconGallery.IsExpanded) return;
        var paths = galleryDirectory?.Children.Where(child => !child.IsDirectory).Select(child => child.FullPath).ToArray() ?? [];
        if (preservePage && galleryPaths.SequenceEqual(paths))
        {
            UpdateIconPageLabel();
            return;
        }
        galleryPaths = paths;
        iconPage = preservePage ? Math.Min(iconPage, Math.Max(galleryPaths.Length - 1, 0) / IconsPerPage) : 0;
        RenderIconPage();
    }

    private void RenderIconPage()
    {
        var tiles = galleryPaths.Skip(iconPage * IconsPerPage).Take(IconsPerPage).Select(path => new TextureTile(path)).ToArray();
        IconsList.ItemsSource = tiles;
        PreviousIconsButton.IsEnabled = iconPage > 0;
        NextIconsButton.IsEnabled = (iconPage + 1) * IconsPerPage < galleryPaths.Length;
        UpdateIconPageLabel();
        thumbnailCancellation?.Cancel();
        if (game is not { } source || tiles.Length == 0) return;
        var cancellation = new CancellationTokenSource();
        thumbnailCancellation = cancellation;
        thumbnailTask = LoadThumbnails(thumbnailTask, source, tiles, cancellation);
    }

    private void UpdateIconPageLabel()
    {
        var pages = (galleryPaths.Length + IconsPerPage - 1) / IconsPerPage;
        IconPageLabel.Text = galleryDirectory == null ? "选择一个目录"
            : pages == 0 ? "此层没有图片" : $"{iconPage + 1:N0} / {pages:N0} 页 · {galleryPaths.Length:N0} 张";
    }

    private async Task LoadThumbnails(Task previous, LocalGameSource source, TextureTile[] tiles, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            await previous;
            foreach (var tile in tiles)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var thumbnail = await Task.Run(() => CreateThumbnail(source.ReadTexture(tile.Path)), token);
                    token.ThrowIfCancellationRequested();
                    tile.SetThumbnail(thumbnail);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    tile.SetFailure(ex.Message);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (thumbnailCancellation == cancellation) thumbnailCancellation = null;
            cancellation.Dispose();
        }
    }

    private async Task StopThumbnails()
    {
        thumbnailCancellation?.Cancel();
        tableIconCancellation?.Cancel();
        await Task.WhenAll(thumbnailTask, tableIconTask);
    }

    internal static BitmapSource CreateBitmap(GameTexture texture)
    {
        var bitmap = BitmapSource.Create(texture.Width, texture.Height, 96, 96, PixelFormats.Bgra32, null,
            texture.Bgra32, checked(texture.Width * 4));
        bitmap.Freeze();
        return bitmap;
    }

    internal static BitmapSource CreateThumbnail(GameTexture texture, int size = 56)
    {
        var bitmap = CreateBitmap(texture);
        var scale = Math.Min(1.0, (double)size / Math.Max(texture.Width, texture.Height));
        if (scale == 1.0) return bitmap;
        var resized = new TransformedBitmap(bitmap, new ScaleTransform(Math.Max(1.0 / texture.Width, scale),
            Math.Max(1.0 / texture.Height, scale)));
        var stride = resized.PixelWidth * 4;
        var pixels = new byte[stride * resized.PixelHeight];
        resized.CopyPixels(pixels, stride, 0);
        var thumbnail = BitmapSource.Create(resized.PixelWidth, resized.PixelHeight, 96, 96, resized.Format, null, pixels, stride);
        thumbnail.Freeze();
        return thumbnail;
    }

    private void PreviousIcons(object sender, RoutedEventArgs e) { iconPage--; RenderIconPage(); }
    private void NextIcons(object sender, RoutedEventArgs e) { iconPage++; RenderIconPage(); }

    private async void IconSelected(object sender, SelectionChangedEventArgs e)
    {
        if (IconsList.SelectedItem is not TextureTile tile) return;
        TexturePath.Text = tile.Path;
        await ShowLocalTexture(tile.Path);
    }

    private async void OpenTexture(object sender, RoutedEventArgs e) => await OpenTexturePath();
    private async void TexturePathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await OpenTexturePath();
    }

    private async Task OpenTexturePath()
    {
        await ShowLocalTexture(TexturePath.Text);
    }

    public async Task ShowTextureAsync(string virtualPath)
    {
        var alreadyOnImages = currentPage == SqPackPage.Images && IsVisible;
        var switchingImageMode = alreadyOnImages && imagePage != ImagePage.Textures;
        if (switchingImageMode) NavigationStarting?.Invoke();
        PageRequested?.Invoke(SqPackPage.Images);
        if (await EnsureGameForNavigation()) await ShowLocalTexture(virtualPath, remember: alreadyOnImages && !switchingImageMode);
    }

    private async Task ShowLocalTexture(string virtualPath, bool remember = true, string? locator = null)
    {
        var path = virtualPath.Trim().Replace('\\', '/').TrimStart('/');
        if (!path.EndsWith(".tex", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".atex", StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith("sqpack:", StringComparison.Ordinal))
        {
            SetStatus("请输入 SqPack 内的 .tex 或 .atex 路径，例如 ui/icon/000000/000001.tex。", true);
            return;
        }
        if (game == null) return;
        var tabs = editors[EditorGroup.Textures];
        await tabs.OpenAsync(path, EditorFileName(path), ReadTexture, LocalTexturePreview.CaptureView,
            refresh: CurrentTexturePath != path && operation == null && tabs.IsCurrent(path));

        async Task ReadTexture()
        {
            if (runningWork is { IsCompleted: false } work) await work;
            if (!tabs.IsCurrent(path) || game is not { } source) return;
            if (remember && CurrentTexturePath != path) NavigationStarting?.Invoke();
            TexturePath.Text = path;
            PathTreeView.RevealFile(TextureTree, path);
            await Work("正在解码纹理…", async token =>
            {
                LocalTexturePreview.SetImage(null);
                CurrentTexturePath = null;
                var bitmap = await Task.Run(() => CreateBitmap(source.ReadTexture(locator ?? path)), token);
                token.ThrowIfCancellationRequested();
                if (!tabs.IsCurrent(path)) return "";
                LocalTexturePreview.SetImage(bitmap, path);
                CurrentTexturePath = path;
                return "已读取 " + path;
            });
        }
    }

    private void ResetPatchImages()
    {
        patchImages = [];
        PathTreeView.Reset(PatchImagesList);
        PatchImagesList.ToolTip = null;
        PatchSummary.Text = PatchCatalogueMessage;
        PatchImageSearch.Clear();
        ApplyPatchImageFilter();
        PatchImagePath.Clear();
        PatchTexturePreview.SetImage(null);
        UpdateControls();
    }

    private async Task ScanPatchImages()
    {
        if (game is not { } source || patch is not { } loaded) return;
        var archives = patchArchives;
        await Work("准备完整扫描…", async token =>
        {
            await patchCatalogueTask.WaitAsync(token);
            var progress = WorkProgress(token);
            var result = await Task.Run(() => PatchImageScanner.Scan(source, loaded, archives, token, progress), token);
            token.ThrowIfCancellationRequested();
            ShowPatchImages(result);
            return "";
        }, forPatch: true);
    }

    private void ShowPatchImages(PatchImageScanResult result)
    {
        patchImages = result.Images;
        PatchImagesList.ToolTip = result.Summary;
        PatchSummary.Text = result.Images.Count == 0 ? "未找到有变化的图片。" : "";
        ApplyPatchImageFilter();
    }

    private void FilterPatchImages(object sender, TextChangedEventArgs e)
    {
        if (initialized) ApplyPatchImageFilter();
    }

    private void ApplyPatchImageFilter()
    {
        var tree = PathTree.Build(patchImages, image => image.Path, PatchImageSearch.Text, image => image.Evidence);
        PathTreeView.SetItems(PatchImagesList, tree, PatchImageSearch.Text);
    }

    private async void PatchImageSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (PathTreeView.IsRestoringSelection(PatchImagesList) || game == null ||
            e.NewValue is not PathTreeNode { Payload: PatchImageEntry entry }) return;
        var tabs = editors[EditorGroup.PatchImages];
        await tabs.OpenAsync(entry.Path, EditorFileName(entry.Path), () => ReadPatchImage(entry.Path), PatchTexturePreview.CaptureView);
    }

    private async Task ReadPatchImage(string path)
    {
        if (runningWork is { IsCompleted: false } work) await work;
        if (!editors[EditorGroup.PatchImages].IsCurrent(path) || game is not { } source) return;
        PathTreeView.RevealFile(PatchImagesList, path);
        await Work("正在读取补丁目标纹理…", async token =>
        {
            PatchTexturePreview.SetImage(null);
            PatchImagePath.Text = path;
            var bitmap = await Task.Run(() => CreateBitmap(source.ReadTexture(path)), token);
            token.ThrowIfCancellationRequested();
            if (!editors[EditorGroup.PatchImages].IsCurrent(path)) return "";
            PatchTexturePreview.SetImage(bitmap, path, "本地 SqPack · 写入候选");
            return "已读取补丁目标纹理";
        }, forPatch: true);
    }

    private sealed class TextureTile(string path) : INotifyPropertyChanged
    {
        public string Path { get; } = path;
        public string Name { get; } = path.StartsWith("sqpack:", StringComparison.Ordinal)
            ? path[(path.LastIndexOf('#') + 1)..] : System.IO.Path.GetFileNameWithoutExtension(path);
        public string Description { get; private set; } = path;
        public BitmapSource? Thumbnail { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetThumbnail(BitmapSource thumbnail)
        {
            Thumbnail = thumbnail;
            PropertyChanged?.Invoke(this, new(nameof(Thumbnail)));
        }

        public void SetFailure(string error)
        {
            Description = $"{Path}\n{error}";
            PropertyChanged?.Invoke(this, new(nameof(Description)));
        }
    }

    private sealed class TableRow(RowKey id, SheetCell[] cells) : INotifyPropertyChanged
    {
        public RowKey Id { get; } = id;
        public string Key => Id.ToString();
        public SheetCell[] Cells { get; private set; } = cells;
        public TableRelatedCell?[]? Related { get; private set; }
        private string[]? gridValues;
        public string[] GridValues => gridValues ??= Cells.Select((cell, index) =>
            Related?[index]?.Relation is { Reference: { } reference } relation ? relation.Label ?? reference : cell.Display).ToArray();
        public bool Resolved { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;
        public void SetPresentation(SheetCell[] values, TableRelatedCell?[]? related, bool resolved)
        {
            Resolved = resolved;
            if (ReferenceEquals(Cells, values) && ReferenceEquals(Related, related)) return;
            Cells = values;
            Related = related;
            gridValues = null;
            PropertyChanged?.Invoke(this, new(null));
        }
    }

    private sealed record TablePage(IReadOnlyList<SheetColumn> Columns, IReadOnlyList<TableRow> Rows, string Language,
        LocalSheetPage Full, SheetData Raw)
    {
        public HashSet<int> IconColumns { get; } = [];
        public HashSet<int> LinkColumns { get; } = [];
        public HashSet<int> PreviewColumns { get; } = [];
    }
}
