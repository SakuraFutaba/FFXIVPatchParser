using System.Windows;
using System.Windows.Controls;

namespace FFXIVPatchParser.Desktop;

public partial class PatchAssetView : UserControl, IDisposable
{
    private sealed record ScanSource(LocalGameSource Game, LoadedPatch Patch, string[] Archives, string? OriginDirectory);

    private ScanSource? source;
    private IReadOnlyList<SqPackFileSystemEntry>? entries;
    private IReadOnlySet<SqPackFileSystemEntry>? confirmedChanges;
    private CancellationTokenSource? scanRequest, filterRequest;
    private SqPackBrowser? preview;

    internal Func<Task>? ChooseOriginDirectory { get; set; }

    internal event Action<WorkspaceEditorDocument>? EditorDocumentOpened;
    internal event Action<ClosedWorkspaceEditor>? EditorClosed;
    internal event Action? EditorTabsChanged;
    internal void RenderEditorTabs(Panel panel)
    {
        if (preview == null) panel.Children.Clear();
        else preview.RenderEditorTabs(panel);
    }
    internal Task CloseCurrentEditorAsync() => preview?.CloseCurrentEditorAsync() ?? Task.CompletedTask;

    public PatchAssetView()
    {
        InitializeComponent();
        AssetsTree.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2 && SqPackBrowser.FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext
                is PathTreeNode { IsDirectory: false }) preview?.PinFileEditor();
        };
    }

    internal void SetSource(LocalGameSource? game, LoadedPatch? patch, string[] archives, string? originDirectory)
    {
        var next = game != null && patch != null && archives.Length > 0 ? new ScanSource(game, patch, archives, originDirectory) : null;
        if (source == next) return;
        CancelReading();
        source = next;
        entries = null;
        confirmedChanges = null;
        PathTreeView.Reset(AssetsTree);
        PreviewHost.ToolTip = AssetsTree.ToolTip = null;
        preview?.SetPatchFileSource(next?.Game);
        StartScan();
    }

    private void ViewVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (PreviewHost == null) return;
        if (IsVisible)
        {
            if (preview == null)
            {
                preview = new SqPackBrowser();
                preview.EditorDocumentOpened += document => EditorDocumentOpened?.Invoke(document with { Key = "Patch/" + document.Key });
                preview.EditorClosed += (_, closed) => EditorClosed?.Invoke(closed);
                preview.EditorTabsChanged += () => EditorTabsChanged?.Invoke();
                preview.FileEditorCleared += () => { PathTreeView.ClearSelection(AssetsTree); PreviewHost.ToolTip = null; };
                preview.FileEditorSelected += entry =>
                {
                    PathTreeView.RevealFile(AssetsTree, entry.Path);
                    PreviewHost.ToolTip = confirmedChanges?.Contains(entry) == true ? "已核实内容变化" : "写入候选";
                };
                preview.SetPatchFileSource(source?.Game);
                PreviewHost.Content = preview;
            }
            preview.ShowPage(SqPackPage.Files);
            StartScan();
        }
        else preview?.SuspendFilePreview();
    }

    private void StartScan()
    {
        if (!IsVisible || CatalogueStatus == null || entries != null || scanRequest != null) return;
        CatalogueStatus.Text = source == null ? "打开补丁 ZIP 并连接对应的目标游戏版本。" : "正在读取变更资源…";
        if (source is { } current) _ = ScanAsync(current);
    }

    private async Task ScanAsync(ScanSource current)
    {
        using var request = new CancellationTokenSource();
        scanRequest = request;
        var token = request.Token;
        var progress = new Progress<string>(message =>
        {
            if (scanRequest == request) CatalogueStatus.Text = message;
        });
        try
        {
            var result = await Task.Run(() => PatchFileSystemScanner.Scan(current.Game, current.Patch, current.Archives,
                token, progress, current.OriginDirectory), token);
            token.ThrowIfCancellationRequested();
            if (scanRequest != request) return;
            entries = result.Entries;
            confirmedChanges = result.ConfirmedChanges;
            AssetsTree.ToolTip = result.Summary;
            await FilterAsync();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (scanRequest == request) CatalogueStatus.Text = "无法读取变更资源 · " + ex.Message;
        }
        finally
        {
            if (scanRequest == request) scanRequest = null;
        }
    }

    private async void FilterChanged(object sender, TextChangedEventArgs e) => await FilterAsync();

    private async Task FilterAsync()
    {
        if (entries is not { } all) return;
        filterRequest?.Cancel();
        using var request = new CancellationTokenSource();
        filterRequest = request;
        var token = request.Token;
        var query = AssetSearch.Text.Trim();
        try
        {
            if (query.Length > 0) await Task.Delay(120, token);
            var tree = await Task.Run(() => PathTree.Build(all, entry => entry.Path, query, entry => entry.Locator, token), token);
            token.ThrowIfCancellationRequested();
            PathTreeView.SetItems(AssetsTree, tree, query);
            CatalogueStatus.Text = tree.Count == 0 ? "没有匹配的变更资源。" : "";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (filterRequest == request) filterRequest = null;
        }
    }

    private void AssetSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (PathTreeView.IsRestoringSelection(AssetsTree) || e.NewValue is not PathTreeNode { Payload: SqPackFileSystemEntry entry })
            return;
        PreviewHost.ToolTip = confirmedChanges?.Contains(entry) == true ? "已核实内容变化" : "写入候选";
        preview?.OpenFileFromTree(entry);
    }

    private async void ChooseOrigin(object sender, RoutedEventArgs e)
    {
        if (ChooseOriginDirectory is { } choose) await choose();
    }

    public void Dispose()
    {
        CancelReading();
        preview?.SetPatchFileSource(null);
    }

    private void CancelReading()
    {
        scanRequest?.Cancel();
        filterRequest?.Cancel();
        scanRequest = filterRequest = null;
    }
}
