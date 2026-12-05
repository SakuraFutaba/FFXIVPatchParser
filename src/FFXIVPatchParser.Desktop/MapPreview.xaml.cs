using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace FFXIVPatchParser.Desktop;

public partial class MapPreview : UserControl
{
    private LocalGameSource? source;
    private IReadOnlyList<NamedMapEntry>? maps;
    private NamedMapEntry? selectedMap;
    private CancellationTokenSource? catalogueRequest, previewRequest;
    private Task catalogueLoad = Task.CompletedTask, previewLoad = Task.CompletedTask;
    private bool updatingList;
    private bool previewComplete;
    private GridLength mapBrowserWidth = new(284);
    private string? displayedPath;
    private readonly LinkedList<CachedScene> scenes = new();
    private readonly Model3DGroup visibleScene = new();
    private int opaqueSceneGroups;
    private readonly PreviewCameraController camera;
    private readonly Dictionary<(uint TerritoryId, string ScenePath), PreviewCameraController.ViewState> mapCameraViews = [];
    private (uint TerritoryId, string ScenePath)? displayedCameraMap;
    private LocalGameSource? cameraSessionSource;
    private Rect3D sceneBounds = Rect3D.Empty;
    private Rect3D terrainBounds = Rect3D.Empty;

    public MapPreview()
    {
        InitializeComponent();
        camera = new(MapSurface, MapViewport, MapCamera, Math.PI * 0.14, Math.PI * 0.22);
        camera.GroundRider = GroundRiderPosition;
        camera.PositionChanged += ShowCameraPosition;
        camera.RiderPoseChanged += (position, yaw, moving) =>
            SetRiderPose(new((float)position.X, (float)position.Y, (float)position.Z), yaw, moving);
        MapVisual.Content = visibleScene;
        MapSurface.IsVisibleChanged += (_, _) => UpdateLobbyPlayback();
    }

    public event EventHandler<ModelTableLinkEventArgs>? RelatedTableRequested;

    internal bool HasFilePreview => (MapSurface.IsVisible && !sceneBounds.IsEmpty)
        || (MapImage.IsVisible && previewComplete);

    internal void ShowMapBrowser(bool visible)
    {
        var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (MapBrowserPanel.Visibility == visibility) return;
        if (!visible) mapBrowserWidth = MapBrowserColumn.Width;
        MapBrowserPanel.Visibility = MapBrowserDivider.Visibility = visibility;
        MapBrowserColumn.MinWidth = visible ? 215 : 0;
        MapBrowserColumn.Width = visible ? mapBrowserWidth : new(0);
        MapDividerColumn.Width = new(visible ? 4 : 0);
        if (visible) StartCatalogue();
    }

    internal Task OpenMapFileAsync(NamedMapEntry entry, bool mapImage)
    {
        if (Editors == null) return ReadMapFileAsync(entry, mapImage);
        var key = $"{entry.TerritoryId}/{entry.MapId}/{entry.ScenePath}";
        return Editors.OpenAsync(key, entry.Name, () => ReadMapFileAsync(entry, mapImage), () =>
        {
            mapImage = ImageMode.IsChecked == true;
            return mapImage ? MapImage.CaptureView() : null;
        }, location: entry.ScenePath);
    }

    private Task ReadMapFileAsync(NamedMapEntry entry, bool mapImage)
    {
        var changed = selectedMap != entry;
        if (changed)
        {
            selectedMap = entry;
            ShowMapInfo(entry);
        }
        updatingList = true;
        try { MapList.SelectedItem = maps?.FirstOrDefault(map => CameraMapKey(map) == CameraMapKey(entry)); }
        finally { updatingList = false; }

        ImageMode.IsEnabled = entry.MapTexturePath != null;
        var mode = mapImage && ImageMode.IsEnabled ? ImageMode : SceneMode;
        if (mode.IsChecked != true) mode.IsChecked = true;
        else if (changed || !previewComplete && previewRequest is null) StartPreview();
        return previewLoad;
    }

    internal void SetSource(LocalGameSource? game)
    {
        if (source == game) return;
        catalogueRequest?.Cancel();
        previewRequest?.Cancel();
        source = game;
        maps = null;
        selectedMap = null;
        scenes.Clear();
        coordinateDrafts.Clear();
        MapList.ItemsSource = null;
        MapCount.Text = "";
        MapName.Text = "区域信息";
        MapSummary.ItemsSource = null;
        MapContentLink.Content = null;
        MapContentLink.Visibility = Visibility.Collapsed;
        MapFields.ItemsSource = null;
        StartPositionControls.Visibility = Visibility.Collapsed;
        ImageMode.IsEnabled = false;
        SceneMode.IsChecked = true;
        ClearPreview();
        SetRiderSource(game);
        StartCatalogue();
    }

    internal async Task StopLoadingAsync()
    {
        catalogueRequest?.Cancel();
        await Task.WhenAll(catalogueLoad, StopPreviewLoadingAsync());
    }

    internal async Task StopPreviewLoadingAsync()
    {
        previewRequest?.Cancel();
        await previewLoad;
        battleLogRequest?.Cancel();
        try { await battleLogLoad; } catch (OperationCanceledException) { }
    }

    private void PageVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (MapList == null) return;
        if (IsVisible)
        {
            StartCatalogue();
            if (selectedMap != null && !previewComplete) StartPreview();
        }
        else previewRequest?.Cancel();
    }

    private void StartCatalogue()
    {
        if (!IsVisible || MapList == null || MapBrowserPanel.Visibility != Visibility.Visible) return;
        _ = PreloadCatalogueAsync();
    }

    internal Task PreloadCatalogueAsync()
    {
        if (source == null)
        {
            MapCount.Text = "请在设置中连接游戏目录";
            return Task.CompletedTask;
        }
        if (maps != null || catalogueRequest is { IsCancellationRequested: false }) return catalogueLoad;
        var request = new CancellationTokenSource();
        catalogueRequest = request;
        catalogueLoad = ReadCatalogueAsync(source, catalogueLoad, request);
        return catalogueLoad;
    }

    private async Task ReadCatalogueAsync(LocalGameSource game, Task previous, CancellationTokenSource request)
    {
        MapCount.Text = "正在读取区域目录…";
        RetryButton.Visibility = Visibility.Collapsed;
        try
        {
            await previous;
            request.Token.ThrowIfCancellationRequested();
            var result = await game.ListNamedMapsAsync(request.Token);
            request.Token.ThrowIfCancellationRequested();
            maps = result;
            ApplyMapFilter();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            MapCount.Text = "读取区域目录失败";
            MapStatus.Text = ex.Message;
            RetryButton.Visibility = Visibility.Visible;
        }
        finally
        {
            if (catalogueRequest == request) catalogueRequest = null;
            request.Dispose();
        }
    }

    private void FilterMaps(object sender, TextChangedEventArgs e) => ApplyMapFilter();

    private void ApplyMapFilter()
    {
        if (MapList == null || maps == null) return;
        var query = MapSearch.Text.Trim();
        var rows = query.Length == 0 ? maps : maps.Where(map => Matches(map, query)).ToArray();
        updatingList = true;
        try
        {
            MapList.ItemsSource = rows;
            if (selectedMap != null)
            {
                var selected = rows.FirstOrDefault(map => CameraMapKey(map) == CameraMapKey(selectedMap));
                MapList.SelectedItem = selected;
                if (selected != null && MapList.IsVisible) MapList.ScrollIntoView(selected);
            }
        }
        finally { updatingList = false; }
        MapCount.Text = rows.Count == 0 ? "没有匹配的地图。" : "";
    }

    private static bool Matches(NamedMapEntry entry, string query) => entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Region.Contains(query, StringComparison.OrdinalIgnoreCase) || entry.Bg.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.ContentName.Contains(query, StringComparison.OrdinalIgnoreCase) || entry.Zone.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.MapCode.Contains(query, StringComparison.OrdinalIgnoreCase) || entry.Category.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.IntendedUse.Contains(query, StringComparison.OrdinalIgnoreCase)
        || (uint.TryParse(query, out var id) && (entry.TerritoryId == id || entry.MapId == id));

    internal WorkspaceEditorTabs? Editors { get; set; }

    internal void CloseEditor()
    {
        previewRequest?.Cancel();
        selectedMap = null;
        MapList.SelectedIndex = -1;
        MapName.Text = "区域信息";
        MapSummary.ItemsSource = MapFields.ItemsSource = null;
        MapContentLink.Visibility = StartPositionControls.Visibility = Visibility.Collapsed;
        ImageMode.IsEnabled = false;
        ClearPreview();
    }

    private void SelectMap(object sender, SelectionChangedEventArgs e)
    {
        if (updatingList || MapList.SelectedItem is not NamedMapEntry entry || selectedMap == entry) return;
        _ = OpenMapFileAsync(entry, ImageMode.IsChecked == true);
    }

    private void ShowMapInfo(NamedMapEntry entry)
    {
        MapName.Text = entry.Name;
        MapSummary.ItemsSource = new MapField[]
        {
            new("区域 ID", entry.TerritoryId == 0 ? "—" : entry.TerritoryId.ToString(), entry.TerritoryId == 0 ? null : "TerritoryType", entry.TerritoryId),
            new("地图 ID", entry.MapId == 0 ? "—" : entry.MapId.ToString(), entry.MapId == 0 ? null : "Map", entry.MapId),
            new("区域用途", entry.IntendedUse.Length == 0 ? "—" : entry.IntendedUse,
                entry.TerritoryId == 0 ? null : "TerritoryIntendedUse", entry.IntendedUseId)
        };
        MapContentLink.Content = new MapField("副本／任务", entry.ContentName, entry.ContentSheet, entry.ContentRowId);
        MapContentLink.Visibility = entry.ContentName.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        MapContentLink.IsEnabled = entry.ContentSheet != null;
        var fields = new List<MapField>();
        if (entry.Zone.Length > 0 && entry.Zone != entry.Name) fields.Add(new("区域", entry.Zone));
        if (entry.Region.Length > 0 && entry.Region != entry.Zone && entry.Region != entry.Name) fields.Add(new("地域", entry.Region));
        if (entry.MapCode.Length > 0) fields.Add(new("地图代号", entry.MapCode));
        fields.Add(new("场景路径", entry.ScenePath));
        if (entry.MapTexturePath is { } texture) fields.Add(new("地图纹理", texture));
        MapFields.ItemsSource = fields;
        ShowStartPosition(entry.TerritoryId);
    }

    private void OpenMapField(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: MapField { Sheet: { } sheet } field })
            RelatedTableRequested?.Invoke(this, new ModelTableLinkEventArgs(sheet, field.RowId));
    }

    private void ChangeMode(object sender, RoutedEventArgs e)
    {
        if (MapSurface == null || MapImage == null) return;
        StartPreview();
    }

    private void ClearPreview()
    {
        ClearRecording();
        battleLogRequest?.Cancel();
        BattleResources.ItemsSource = null;
        BattleResourceDetails.Clear();
        RememberMapCamera();
        ClearTitleCamera();
        ClearEnvironment();
        MapEffectControls.Visibility = Visibility.Collapsed;
        MapEffectChoice.ItemsSource = null;
        previewComplete = false;
        displayedPath = null;
        layoutComparison?.Cancel();
        LayoutDifferenceVisual.Content = null;
        LayoutDifferenceText.Clear();
        LocalEvents.ItemsSource = null;
        LayoutTree.DataContext = null;
        camera.SetSceneryDistance(0);
        lobbyLayers = [];
        lobbyMapColors = null;
        lobbyMapFrame = -1;
        lobbyClock.Reset();
        UpdateLobbyPlayback();
        visibleScene.Children.Clear();
        MapViewport.Children.Remove(RiderVisual);
        RiderControls.Visibility = Visibility.Collapsed;
        provisionalRiderStart = null;
        groundSample = null;
        FocusedObject.Text = "";
        FocusedObject.ToolTip = null;
        opaqueSceneGroups = 0;
        sceneBounds = terrainBounds = Rect3D.Empty;
        SetSceneEntrance(null);
        camera.SetBounds(sceneBounds, terrainBounds);
        MapImage.SetImage(null);
        EmptyScene.Visibility = Visibility.Visible;
        EmptyScene.Text = "选择一个区域查看 3D 场景";
        ResetCameraButton.IsEnabled = ResetNearCameraButton.IsEnabled = false;
        RefreshStartPositionControls();
        MapStatus.Text = "";
        MapName.ToolTip = null;
        CancelButton.Visibility = RetryButton.Visibility = Visibility.Collapsed;
    }

    private static (uint TerritoryId, string ScenePath) CameraMapKey(NamedMapEntry entry)
        => (entry.TerritoryId, entry.ScenePath.Replace('\\', '/').ToLowerInvariant());

    private void RememberMapCamera()
    {
        // 镜头归属于实际显示的场景；此时 selectedMap 可能已经切到下一个区域。
        if (cameraSessionSource != source)
        {
            mapCameraViews.Clear();
            cameraSessionSource = source;
        }
        else if (displayedCameraMap is { } key && !sceneBounds.IsEmpty)
            mapCameraViews[key] = camera.CaptureView();
        displayedCameraMap = null;
    }

    private void StartPreview()
    {
        previewRequest?.Cancel();
        ClearPreview();
        var showImage = ImageMode.IsChecked == true;
        MapSurface.Visibility = showImage ? Visibility.Collapsed : Visibility.Visible;
        MapImage.Visibility = showImage ? Visibility.Visible : Visibility.Collapsed;
        if (!IsVisible || source is not { } game || selectedMap is not { } entry) return;

        var request = new CancellationTokenSource();
        previewRequest = request;
        if (!showImage && !IsLobbyMap(entry)) camera.BeginRiderSceneLoad();
        CancelButton.Visibility = Visibility.Visible;
        EmptyScene.Text = "正在读取场景数据…";
        MapStatus.Text = showImage ? "正在读取地图纹理…" : "正在读取场景布局…";
        previewLoad = LoadPreviewAsync(game, entry, showImage, previewLoad, request);
    }

    private async Task LoadPreviewAsync(LocalGameSource game, NamedMapEntry entry, bool showImage, Task previous,
        CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            await previous;
            token.ThrowIfCancellationRequested();
            if (showImage && entry.MapTexturePath is { } texturePath)
            {
                var image = await Task.Run(() => ReadMapImage(game, texturePath, token), token);
                token.ThrowIfCancellationRequested();
                MapImage.SetImage(image, texturePath, entry.Name);
                MapImage.FitToWindow();
                previewComplete = true;
                MapStatus.Text = "";
            }
            else await LoadSceneAsync(game, entry, token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (previewRequest == request)
            {
                EmptyScene.Text = "已取消预览";
                MapStatus.Text = sceneBounds.IsEmpty ? "已取消加载" : "已取消加载 · 可继续查看已加载的部分";
                RetryButton.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            if (previewRequest != request) return;
            EmptyScene.Text = "此区域的场景暂时无法预览";
            MapStatus.Text = $"读取失败 · {ex.Message}";
            RetryButton.Visibility = Visibility.Visible;
        }
        finally
        {
            if (previewRequest == request)
            {
                camera.FinishRiderSceneLoad();
                previewRequest = null;
                CancelButton.Visibility = Visibility.Collapsed;
            }
            request.Dispose();
        }
    }

    private static BitmapSource ReadMapImage(LocalGameSource game, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var texture = game.ReadTexture(path);
        var image = BitmapSource.Create(texture.Width, texture.Height, 96, 96, PixelFormats.Bgra32, null, texture.Bgra32, texture.Width * 4);
        image.Freeze();
        return image;
    }

    private void CancelPreview(object sender, RoutedEventArgs e) => previewRequest?.Cancel();

    private void RetryPreview(object sender, RoutedEventArgs e)
    {
        if (maps == null) StartCatalogue();
        else StartPreview();
    }

    private sealed record MapField(string Label, string Value, string? Sheet = null, uint RowId = 0)
    {
        public bool HasLink => Sheet != null;
        public string Tooltip => Sheet == null ? $"{Label} {Value}" : $"{Label} {Value} · 打开 {Sheet} #{RowId}";
    }
    private sealed record CachedScene(string Path, Model3D[] Groups, Rect3D Bounds, Rect3D TerrainBounds,
        Point3D? Entrance, string Summary, string? Warning, LayoutLayerNode[] Layout, LayoutEventNode[] Events);
}
