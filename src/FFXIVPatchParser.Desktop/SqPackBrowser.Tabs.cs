using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public partial class SqPackBrowser
{
    internal bool IsResearchTableMode { get; private set; }

    internal void ShowTableMode(bool research)
    {
        IsResearchTableMode = research;
        CloseTablePopups();
        UpdateVisiblePanels();
        RenderLocalTableTabs();
        DisplayBrowserStatus();
        EditorTabsChanged?.Invoke();
    }

    internal void SetTableTabHeader(ContentControl header, bool useHeader)
    {
        InlineTableTabs.Visibility = currentPage == SqPackPage.Files ? Visibility.Collapsed : Visibility.Visible;
        var target = useHeader ? header : InlineTableTabs;
        if (target.Content == TableTabsScroll) return;
        (useHeader ? InlineTableTabs : header).Content = null;
        target.Content = TableTabsScroll;
    }

    private sealed record LocalTableState(TablePage? Page, int Offset, KeyValuePair<int, string>[] Filters,
        bool Related, bool ShowAllLines, Action Restore);
    private sealed class LocalTableSession
    {
        public TableTabCollection<LocalTableState> Tabs { get; } = new();
        public string? SelectedTable { get; set; }
    }

    private readonly LocalTableSession tableBrowserSession = new(), fileTableSession = new();
    private LocalTableSession TableSession => currentPage == SqPackPage.Files ? fileTableSession : tableBrowserSession;
    private TableTabCollection<LocalTableState> localTableTabs => TableSession.Tabs;
    public string? CurrentTableName => selectedTable;

    private void SaveTableSession()
    {
        SaveLocalTableTab();
        TableSession.SelectedTable = selectedTable;
    }

    private void RestoreTableSession()
    {
        tableIconCancellation?.Cancel();
        selectedTable = TableSession.SelectedTable;
        ResetTable();
        showRelations = true;
        TableModeButton.Content = "切换至 Raw";
        if (selectedTable is { } name && localTableTabs.State(name) is { } state)
        {
            ApplyLocalTableState(state);
            var session = TableSession;
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (session == TableSession && selectedTable == name && ReferenceEquals(tablePage, state.Page)) state.Restore();
            }, DispatcherPriority.Loaded);
        }
        RenderLocalTableTabs();
    }

    private void ClearTableSessions()
    {
        foreach (var session in new[] { tableBrowserSession, fileTableSession })
        {
            session.Tabs.Clear();
            session.SelectedTable = null;
        }
        selectedTable = null;
        ResetTable();
        RenderLocalTableTabs();
    }

    private void SaveLocalTableTab()
    {
        if (selectedTable is { } name && localTableTabs.Contains(name))
            localTableTabs[name] = new(tablePage, firstTableOffset, columnFilters.ToArray(), showRelations, showAllTableLines, TableTabs.Capture(TableGrid));
    }

    private bool IsResearchTablePage => currentPage == SqPackPage.Tables && IsResearchTableMode;

    private void RenderLocalTableTabs() => TableTabs.Render(LocalTableTabStrip, localTableTabs.Names,
        IsResearchTablePage ? null : selectedTable, localTableTabs.Preview, async name =>
        {
            if (IsResearchTablePage) PageRequested?.Invoke(SqPackPage.Tables);
            await OpenLocalTableAsync(name);
        }, PinLocalTable, async name => await CloseLocalTableTab(name),
        move: (name, target, after) => { if (localTableTabs.Move(name, target, after)) RenderLocalTableTabs(); });

    private void PinLocalTable(string name)
    {
        if (localTableTabs.Pin(name)) RenderLocalTableTabs();
    }

    public Task OpenLocalTableAsync(string name) => ShowLocalTableAsync(name, pin: false);

    private async Task ShowLocalTableAsync(string name, bool pin)
    {
        if (pin) PinLocalTable(name);
        if (operation != null || closing || game == null) return;
        if (name == selectedTable && tablePage != null) return;
        if (currentPage != SqPackPage.Files) NavigationStarting?.Invoke();
        SaveLocalTableTab();
        tableIconCancellation?.Cancel();
        selectedTable = name;
        ResetTable();
        localTableTabs.Open(name);
        if (currentPage == SqPackPage.Tables)
        {
            var version = editorSourceVersion;
            EditorDocumentOpened?.Invoke(new("Tables/" + name, name, name, () =>
                version == editorSourceVersion ? OpenLocalTableAsync(name) : Task.CompletedTask));
        }
        if (pin) localTableTabs.Pin(name);
        var state = localTableTabs.State(name);
        if (state?.Page != null)
        {
            ApplyLocalTableState(state);
            state.Restore();
        }
        else
        {
            RenderLocalTableTabs();
            await ReadRows();
        }
        RenderLocalTableTabs();
    }

    private void ApplyLocalTableState(LocalTableState state)
    {
        tablePage = state.Page;
        firstTableOffset = state.Offset;
        foreach (var pair in state.Filters) columnFilters[pair.Key] = pair.Value;
        showRelations = state.Related;
        showAllTableLines = state.ShowAllLines;
        TableModeButton.Content = showRelations ? "切换至 Raw" : "切换至关联";
        RenderTable();
        QueueTablePresentation();
    }

    private async Task CloseLocalTableTab(string name)
    {
        if (operation != null) return;
        if (selectedTable == name) SaveLocalTableTab();
        var tabs = localTableTabs;
        var state = tabs.State(name);
        var index = tabs.Close(name);
        if (index < 0) return;
        if (tabs == tableBrowserSession.Tabs)
        {
            var version = editorSourceVersion;
            bool CanReopen() => version == editorSourceVersion && !tabs.Contains(name);
            EditorClosed?.Invoke(EditorGroup.NativeTables, new("Tables/" + name, CanReopen, async () =>
            {
                if (!CanReopen()) return;
                tabs.RestorePinned(name, index, state);
                await OpenLocalTableAsync(name);
            }));
        }
        if (selectedTable == name)
        {
            NavigationStarting?.Invoke();
            tableIconCancellation?.Cancel();
            selectedTable = null;
            ResetTable();
            if (localTableTabs.Count > 0) await OpenLocalTableAsync(localTableTabs.Names.ElementAt(Math.Min(index, localTableTabs.Count - 1)));
        }
        RenderLocalTableTabs();
    }

    private void CopyLocalTableName(object sender, MouseButtonEventArgs e) => TableTabs.CopyName(sender, e);

    private async void ClickLocalTable(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<System.Windows.Controls.TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext
            is PathTreeNode { IsDirectory: false, Payload: string name })
        {
            var session = TableSession;
            await session.Tabs.OpenFromTreeAsync(name, e.ClickCount == 2, (next, pin) =>
                session == TableSession ? ShowLocalTableAsync(next, pin) : Task.CompletedTask);
        }
    }
}
