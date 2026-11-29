using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Vector3 = System.Numerics.Vector3;
using Matrix4x4 = System.Numerics.Matrix4x4;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public partial class MapPreview
{
    private static readonly DiffuseMaterial TerrainMaterial = CreateMaterial(150, 162, 133);
    private static readonly DiffuseMaterial SceneryMaterial = CreateMaterial(180, 190, 199);
    private static readonly DiffuseMaterial FoliageMaterial = CreateMaterial(117, 154, 120);
    private sealed class ScenePickTarget(GameTerritoryInstance instance)
    {
        public GameTerritoryInstance Instance { get; } = instance;
        public Rect3D Bounds = Rect3D.Empty;
    }

    private sealed record VertexRange(int End, ScenePickTarget Target);
    private static readonly ConditionalWeakTable<MeshGeometry3D, VertexRange[]> pickRanges = new();

    private void FocusSceneObject(object sender, MouseButtonEventArgs e)
    {
        InterruptTitleCamera(sender, e);
        if (e.ChangedButton != MouseButton.Left || e.ClickCount != 2 || sceneBounds.IsEmpty) return;
        if (!TryFocusSceneObject(e.GetPosition(MapViewport))) return;
        MapSurface.Focus();
        e.Handled = true;
    }

    private bool TryFocusSceneObject(Point position)
    {
        ScenePickTarget? target = null;
        var nearest = double.PositiveInfinity;
        VisualTreeHelper.HitTest(MapViewport, null, result =>
        {
            if (result is RayMeshGeometry3DHitTestResult hit && hit.DistanceToRayOrigin < nearest &&
                pickRanges.TryGetValue(hit.MeshHit, out var ranges))
            {
                var range = Array.Find(ranges, range => hit.VertexIndex1 < range.End);
                if (range != null)
                {
                    nearest = hit.DistanceToRayOrigin;
                    target = range.Target;
                }
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(position));
        if (target == null) return false;
        camera.FocusBounds(target.Bounds);
        FocusedObject.Text = $"已聚焦 {Path.GetFileName(target.Instance.ModelPath)}";
        FocusedObject.ToolTip = target.Instance.Layer + "\n" + target.Instance.ModelPath;
        return true;
    }

    private void ResetView(object sender, RoutedEventArgs e)
    {
        InterruptTitleCamera(sender, e);
        MapCamera.FieldOfView = DefaultMapFieldOfView;
        MapCamera.UpDirection = new Vector3D(0, 1, 0);
        if (IsLobbyMap(selectedMap)) FrameLobbyView(selectedMap!);
        else camera.Reset();
        FocusedObject.Text = "";
        FocusedObject.ToolTip = null;
        MapSurface.Focus();
    }

    private void ResetNearView(object sender, RoutedEventArgs e)
    {
        camera.ResetAtDistance(20);
        FocusedObject.Text = "";
        FocusedObject.ToolTip = null;
        MapSurface.Focus();
    }

    private (int Frames, ModelPreview.ItemEffectLayer Layer)[] lobbyLayers = [];
    private readonly Stopwatch lobbyClock = new();
    private Task<ModelPreview.ItemEffectLayer[]>? lobbyMapColors;
    private int lobbyMapFrame = -1;

    private void UpdateLobbyPlayback()
    {
        CompositionTarget.Rendering -= DrawLobbyFrame;
        lobbyClock.Stop();
        if ((lobbyLayers.Length == 0 && titleCamera == null) || !MapSurface.IsVisible) return;
        lobbyClock.Start();
        CompositionTarget.Rendering += DrawLobbyFrame;
    }

    private void DrawLobbyFrame(object? sender, EventArgs args)
    {
        var elapsed = lobbyClock.Elapsed.TotalSeconds;
        UpdateTitleCamera(elapsed);
        if (lobbyMapColors is { IsCompleted: true } completed)
        {
            lobbyMapColors = null;
            if (completed.Exception is { } error)
            {
                CompositionTarget.Rendering -= DrawLobbyFrame;
                MapName.ToolTip = error.GetBaseException().Message;
                return;
            }
            foreach (var layer in completed.Result) ModelPreview.ApplyItemEffectColor(layer);
        }
        var frame = (int)(elapsed * 30) * 2;
        if (lobbyMapColors != null || lobbyMapFrame == frame) return;
        lobbyMapFrame = frame;
        var colors = new List<(ModelPreview.ItemEffectLayer Layer, int Age)>();
        foreach (var (frames, layer) in lobbyLayers)
            ModelPreview.UpdateItemEffectLayer(layer, Matrix4x4.Identity, frame % frames, 1, MapCamera, pendingColors: colors);
        if (colors.Count > 0) lobbyMapColors = ModelPreview.PrepareItemEffectColorsAsync(colors);
    }
    private async Task LoadSceneAsync(LocalGameSource game, NamedMapEntry entry, CancellationToken token)
    {
        displayedPath = entry.ScenePath;
        await ShowEnvironmentAsync(game, entry, token);
        await ShowMapEffectsAsync(game, entry, token);
        if (scenes.FirstOrDefault(cached => cached.Path == entry.ScenePath) is { } cached)
        {
            LocalEvents.ItemsSource = cached.Events;
            LayoutTree.DataContext = cached.Layout;
            scenes.Remove(cached);
            scenes.AddFirst(cached);
            foreach (var group in cached.Groups) visibleScene.Children.Add(group);
            sceneBounds = cached.Bounds;
            terrainBounds = cached.TerrainBounds;
            SetSceneEntrance(cached.Entrance);
            camera.SetBounds(sceneBounds, CameraFramingBounds());
            previewComplete = true;
            ShowCameraControls();
            MapStatus.Text = "";
            MapName.ToolTip = cached.Warning == null ? cached.Summary : $"{cached.Summary}\n{cached.Warning}";
            return;
        }

        var managedGroupIds = MapEffectChoice.Items.OfType<MapEffectOption>()
            .Where(option => option.Binding.Timelines.Any(t => t.Name is "bg_on" or "bg_off"))
            .Select(option => option.Binding.LayoutId).ToHashSet();
        LayoutEventNode[] eventLabels = [];
        LayoutLayerNode[] layoutTree = [];
        long drawTriangles = 0;
        var result = await Task.Run(() =>
        {
            var layout = game.ReadTerritoryLayout(entry.ScenePath, token);
            layoutTree = LayoutLayerNode.Build(layout);
            eventLabels = layout.Events.Select(LayoutEventNode.FromEvent)
                .Concat(layout.Markers.Select(LayoutEventNode.FromMarker)).ToArray();
            var entrance = FindSceneEntrance(game, entry.ScenePath, token);
            var models = new Dictionary<string, IReadOnlyList<GameModelMesh>>(StringComparer.OrdinalIgnoreCase);
            var materials = new Dictionary<string, IReadOnlyList<GameModelMaterial>>(StringComparer.OrdinalIgnoreCase);
            var surfaces = new Dictionary<(string Path, GameMaterialAlphaMode Alpha, byte Cutoff), DiffuseMaterial>();
            var clippedMeshes = new Dictionary<(GameModelMesh Mesh, GameModelMaterial Material), GameModelMesh>();
            var progress = new SceneProgress(batch =>
            {
                token.ThrowIfCancellationRequested();
                foreach (var model in batch.Models) models.Add(model.Key, model.Value);
                foreach (var material in batch.Materials) materials.Add(material.Key, material.Value);
                var geometry = batch.Instances.GroupBy(instance => managedGroupIds.Contains(instance.RootSharedGroupId)
                        ? instance.RootSharedGroupId : 0)
                    .Select(group => (LayoutId: group.Key, Mesh: BuildSceneBatch(group.ToArray(), models, materials, surfaces, clippedMeshes, token)))
                    .ToArray();
                drawTriangles += geometry.Sum(group => group.Mesh.TriangleCount);
                Dispatcher.Invoke(() =>
                {
                    if (token.IsCancellationRequested || displayedPath != entry.ScenePath) return;
                    if (sceneBounds.IsEmpty) SetSceneEntrance(entrance);
                    foreach (var (layoutId, mesh) in geometry) ShowSceneGroup(mesh.Opaque, mesh.Transparent, mesh.Terrain, layoutId);
                    MapStatus.Text = $"已加载 {batch.LoadedInstances:N0} / {batch.TotalInstances:N0} 个场景实例";
                }, DispatcherPriority.Background, token);
            });
            var compactScene = layout.Instances.Count <= 768;
            return game.LoadTerritoryGeometry(layout, new()
            {
                BatchSize = 384,
                MaxTriangles = compactScene ? 2_000_000 : 1_000_000,
                TextureMaxDimension = compactScene ? 512 : 256,
                PreviewLod = compactScene ? 0 : layout.Instances.Count > 3000 ? 2 : 1
            }, progress, token);
        }, token);
        token.ThrowIfCancellationRequested();
        LocalEvents.ItemsSource = eventLabels;
        LayoutTree.DataContext = layoutTree;
        if (entry.Category == "标题场景" || entry.Bg == "ffxiv/zon_z1/chr/z1c1/level/z1c1")
        {
            if (result.Instances.Count == 0)
            {
                // 纯特效大厅场景以黑色合成，避免地图的白色雾底覆盖加色细节。
                ClearEnvironment();
                MapSurface.Background = Brushes.Black;
            }
            var basePath = entry.ScenePath[..(entry.ScenePath.LastIndexOf("/level/", StringComparison.Ordinal) + 1)];
            var (effects, cutCamera) = await Task.Run(() =>
                (game.ReadLobbyEffects(basePath, token), ReadSceneTitleCamera(game, entry, token)), token);
            token.ThrowIfCancellationRequested();
            var group = new Model3DGroup();
            lobbyLayers = effects.Where(effect => effect.FrameCount > 0)
                .SelectMany(effect => effect.Tracks.Select(track => (effect.FrameCount,
                    ModelPreview.CreateItemEffectLayer(track, null) with { SceneLight = true }))).ToArray();
            foreach (var (_, layer) in lobbyLayers) group.Children.Add(layer.Model);
            if (sceneBounds.IsEmpty && lobbyLayers.Length == 0)
            {
                EmptyScene.Text = "此标题场景的特效轨道尚未支持";
                MapStatus.Text = "";
                previewComplete = true;
                return;
            }
            visibleScene.Children.Add(group);
            if (sceneBounds.IsEmpty) sceneBounds = new Rect3D(-2, 0, -2, 4, 4, 4);
            camera.SetBounds(sceneBounds, CameraFramingBounds());
            camera.SetSceneryDistance(4096);
            ShowCameraControls();
            titleCamera = cutCamera;
            ReplayTitleCameraButton.Visibility = cutCamera == null ? Visibility.Collapsed : Visibility.Visible;
            if (cutCamera != null && !mapCameraViews.ContainsKey(CameraMapKey(entry))) StartTitleCamera();
            MapStatus.Text = "";
            MapName.ToolTip = $"{drawTriangles:N0} 个三角面 · {lobbyLayers.Length:N0} 条动态特效轨道";
            UpdateLobbyPlayback();
            previewComplete = true;
            return;
        }
        if (sceneBounds.IsEmpty)
        {
            EmptyScene.Text = "此区域没有可显示的静态场景";
            MapStatus.Text = result.Warnings.FirstOrDefault() ?? "可切换到游戏地图查看平面图。";
            previewComplete = true;
            return;
        }
        var summary = $"{result.Instances.Count:N0} 个实例 · {drawTriangles:N0} 个三角面"
            + (result.IsTruncated ? " · 已达到预览上限" : "");
        MapStatus.Text = "";
        var warning = result.Warnings.Count == 0 ? null : string.Join("\n", result.Warnings.Take(12));
        MapName.ToolTip = warning == null ? summary : $"{summary}\n{warning}";
        previewComplete = true;
        SettleSavedRiderStart();
        scenes.AddFirst(new CachedScene(entry.ScenePath, visibleScene.Children.ToArray(), sceneBounds, terrainBounds,
            sceneEntrance, summary, warning, layoutTree, eventLabels));
        if (scenes.Count > 2) scenes.RemoveLast();
    }

    private async Task ShowEnvironmentAsync(LocalGameSource game, NamedMapEntry entry, CancellationToken token)
    {
        try
        {
            var (environment, timeline, textures, icons) = await Task.Run(() =>
            {
                var metadata = game.ReadTerritoryEnvironment(entry.ScenePath, token);
                GameEnvironmentTimeline? lighting = null;
                if (metadata.EnvironmentPaths.FirstOrDefault() is { } path)
                {
                    try { lighting = game.ReadEnvironmentTimeline(path, token); }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or OverflowException) { }
                }
                var sky = lighting == null ? [] : ReadSkyTextures(game, lighting, token);
                return (metadata, lighting, sky, ReadWeatherIcons(game, metadata, token));
            }, token);
            token.ThrowIfCancellationRequested();
            if (displayedPath != entry.ScenePath) return;
            SetEnvironment(environment, timeline, textures, icons);
            var fields = (MapFields.ItemsSource as IEnumerable<MapField> ?? []).Where(field =>
                field.Label != "环境资源").ToList();
            foreach (var path in environment.EnvironmentPaths) fields.Add(new("环境资源", path));
            MapFields.ItemsSource = fields;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
            or NotSupportedException or IndexOutOfRangeException or OverflowException)
        {
            // 环境解析尚未覆盖所有版本，静态场景仍可独立预览。
        }
    }

    private void ShowSceneGroup(Model3DGroup opaque, Model3DGroup transparent, Rect3D terrain, uint layoutId)
    {
        var bounds = opaque.Bounds;
        bounds.Union(transparent.Bounds);
        if (bounds.IsEmpty) return;
        groundSample = null;
        if (opaque.Children.Count > 0) visibleScene.Children.Insert(opaqueSceneGroups++, MakePhaseGroup(opaque, layoutId));
        if (transparent.Children.Count > 0) visibleScene.Children.Add(MakePhaseGroup(transparent, layoutId));
        var first = sceneBounds.IsEmpty;
        sceneBounds.Union(bounds);
        terrainBounds.Union(terrain);
        camera.SetBounds(sceneBounds, CameraFramingBounds());
        if (first) ShowCameraControls();
    }

    private void ShowCameraControls()
    {
        EmptyScene.Visibility = Visibility.Collapsed;
        var lobby = IsLobbyMap(selectedMap);
        if (!lobby && !MapViewport.Children.Contains(RiderVisual)) MapViewport.Children.Add(RiderVisual);
        RiderControls.Visibility = lobby ? Visibility.Collapsed : Visibility.Visible;
        ResetCameraButton.IsEnabled = true;
        ResetNearCameraButton.IsEnabled = !lobby;
        if (selectedMap is { } entry)
        {
            displayedCameraMap = CameraMapKey(entry);
            if (mapCameraViews.TryGetValue(displayedCameraMap.Value, out var view)) camera.RestoreView(view);
            else if (lobby) FrameLobbyView(entry);
            else FrameInitialRider();
        }
        else FrameInitialRider();
        camera.FinishRiderSceneLoad();
        RefreshStartPositionControls();
        UpdateStartButton();
        if (MapList.IsKeyboardFocusWithin || SceneMode.IsKeyboardFocused) MapSurface.Focus();
    }

    private static bool IsLobbyMap(NamedMapEntry? entry) => entry?.Category is "标题场景" or "角色创建";

    private void FrameLobbyView(NamedMapEntry entry)
    {
        // 3.0 至 5.0 的主要标题光效沿 XY 平面展开，按原模型范围正向取景。
        (double X, double Y, double Distance) framing = entry.Bg switch
        {
            "ffxiv/zon_z1/chr/z1c1/level/z1c1" => (0, 1, 3),
            "ex1/05_zon_z2/chr/z2c1/level/z2c1" => (0, 0, 8),
            "ex2/05_zon_z3/chr/z3c1/level/z3c1" => (0, 0, 38),
            "ex3/05_zon_z4/chr/z4c1/level/z4c1" => (-0.77, 0.3, 9),
            _ => default
        };
        if (framing.Distance == 0) camera.Reset();
        else camera.RestoreView(new(new Point3D(framing.X, framing.Y, framing.Distance), 0, 0,
            new Point3D(framing.X, framing.Y, 0)));
    }

    private void FrameInitialRider()
    {
        provisionalRiderStart = null;
        if (ApplyStartPosition()) return;
        camera.FollowRiderAt(DefaultRiderPosition());
    }

    private Point3D DefaultRiderPosition()
    {
        if (sceneEntrance is { } entrance) return entrance;
        var bounds = terrainBounds.SizeX >= 1 && terrainBounds.SizeZ >= 1 ? terrainBounds : sceneBounds;
        return new(bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2);
    }

    private Point3D? groundSample;

    private Point3D GroundRiderPosition(Point3D position)
    {
        if (groundSample is { } previous && position == previous)
            return new(position.X, previous.Y, position.Z);
        var height = double.NegativeInfinity;
        foreach (Model3DGroup group in visibleScene.Children)
        {
            var geometry = group;
            if (phaseGroups.TryGetValue(group, out var phase))
            {
                if (group.Children.Count == 0) continue;
                geometry = phase.Original;
            }
            if (groundIndices.TryGetValue(geometry, out var index)) index.Sample(position, ref height);
        }
        if (double.IsNegativeInfinity(height)) height = position.Y;
        groundSample = new Point3D(position.X, height, position.Z);
        return groundSample.Value;
    }

    private Rect3D CameraFramingBounds()
    {
        // 有些副本只在地下保留几块很小的占位地形，取景时用出生圈周边或场景范围。
        if (terrainBounds.SizeX >= 1 && terrainBounds.SizeZ >= 1) return terrainBounds;
        return sceneEntrance is { } point
            ? new Rect3D(point.X - 24, point.Y - 4, point.Z - 24, 48, 12, 48)
            : Rect3D.Empty;
    }

    private void FocusLayoutEvent(object sender, System.Windows.Controls.SelectionChangedEventArgs args)
    {
        if (LocalEvents.SelectedItem is not LayoutEventNode node) return;
        var p = node.Position;
        camera.FocusBounds(new Rect3D(p.X - 1, p.Y - 1, p.Z - 1, 2, 2, 2));
        FocusedObject.Text = node.Label;
    }

    private static Point3D? FindSceneEntrance(LocalGameSource game, string path, CancellationToken token)
    {
        try
        {
            var entrances = game.ReadTerritoryEntrancePositions(path, token);
            return entrances.Count == 1 ? new Point3D(entrances[0].X, entrances[0].Y, entrances[0].Z) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or NotSupportedException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static (Model3DGroup Opaque, Model3DGroup Transparent, Rect3D Terrain, long TriangleCount) BuildSceneBatch(
        IReadOnlyList<GameTerritoryInstance> instances,
        Dictionary<string, IReadOnlyList<GameModelMesh>> models,
        Dictionary<string, IReadOnlyList<GameModelMaterial>> materials,
        Dictionary<(string Path, GameMaterialAlphaMode Alpha, byte Cutoff), DiffuseMaterial> surfaces,
        Dictionary<(GameModelMesh Mesh, GameModelMaterial Material), GameModelMesh> clippedMeshes, CancellationToken token)
    {
        // 同一贴图的网格合并后提交，避免每个实例单独绘制。
        var opaque = new Model3DGroup();
        var transparent = new Model3DGroup();
        var terrainBounds = Rect3D.Empty;
        long triangleCount = 0;
        var batches = new Dictionary<(DiffuseMaterial Material, bool TwoSided, bool Terrain, bool UsesAlpha, bool HasNormals), SceneMesh>();
        foreach (var instance in instances)
        {
            token.ThrowIfCancellationRequested();
            var target = new ScenePickTarget(instance);
            materials.TryGetValue(instance.ModelPath, out var modelMaterials);
            var foliage = IsFoliage(instance.ModelPath);
            var fallback = instance.IsTerrain ? TerrainMaterial : foliage ? FoliageMaterial : SceneryMaterial;
            var reverseWinding = instance.Transform.GetDeterminant() < 0;
            var invertible = Matrix4x4.Invert(instance.Transform, out var inverse);
            var normalMatrix = Matrix4x4.Transpose(inverse);
            foreach (var sourceMesh in models[instance.ModelPath])
            {
                var mesh = sourceMesh;
                var info = modelMaterials != null && mesh.TextureCoordinates.Length == mesh.Positions.Length &&
                    (uint)mesh.MaterialIndex < modelMaterials.Count ? modelMaterials[mesh.MaterialIndex] : null;
                var texture = info?.DiffuseTexture;
                var clipped = texture != null && info!.AlphaMode == GameMaterialAlphaMode.Mask;
                if (clipped)
                {
                    var clipKey = (sourceMesh, info!);
                    if (!clippedMeshes.TryGetValue(clipKey, out mesh))
                    {
                        mesh = PreviewAlphaGeometry.Clip(sourceMesh, texture!, PreviewSurfaceMaterial.CutoffByte(info!), token);
                        clippedMeshes.Add(clipKey, mesh);
                    }
                }
                var indices = mesh.TriangleIndices;
                if (indices.Length == 0) continue;
                triangleCount += indices.Length / 3;
                // 孔洞已从几何中删除，剩余面按不透明材质写深度，交叉叶片无需排序。
                var alpha = clipped ? GameMaterialAlphaMode.Opaque : info?.AlphaMode ?? GameMaterialAlphaMode.Opaque;
                var usesAlpha = texture != null && alpha != GameMaterialAlphaMode.Opaque;
                var material = texture == null ? fallback : GetSurface(texture, alpha, PreviewSurfaceMaterial.CutoffByte(info!), surfaces);
                var key = (Material: material, TwoSided: texture == null || foliage || usesAlpha || clipped, Terrain: instance.IsTerrain,
                    UsesAlpha: usesAlpha, HasNormals: invertible && mesh.Normals.Length == mesh.Positions.Length);
                if (!batches.TryGetValue(key, out var batch))
                    batches.Add(key, batch = new SceneMesh());
                if (batch.Indices.Count != 0 &&
                    (batch.Points.Count + mesh.Positions.Length > 20_000 || batch.Indices.Count + mesh.TriangleIndices.Length > 60_000))
                {
                    var bounds = AddSurface(usesAlpha ? transparent : opaque, batch, material, key.TwoSided);
                    if (instance.IsTerrain) terrainBounds.Union(bounds);
                    batches[key] = batch = new SceneMesh();
                }
                var start = batch.Points.Count;
                for (var vertex = 0; vertex < mesh.Positions.Length; vertex++)
                {
                    var transformed = Vector3.Transform(mesh.Positions[vertex], instance.Transform);
                    var point = new Point3D(transformed.X, transformed.Y, transformed.Z);
                    batch.Points.Add(point);
                    target.Bounds.Union(point);
                    if (key.HasNormals)
                    {
                        var normal = Vector3.TransformNormal(mesh.Normals[vertex], normalMatrix);
                        var length = normal.Length();
                        normal = float.IsFinite(length) && length > 0 ? normal / length : Vector3.Zero;
                        batch.Normals.Add(new Vector3D(normal.X, normal.Y, normal.Z));
                    }
                    if (texture != null)
                    {
                        var uv = mesh.TextureCoordinates[vertex];
                        batch.Uv.Add(new Point(float.IsFinite(uv.X) ? uv.X : 0, float.IsFinite(uv.Y) ? uv.Y : 0));
                    }
                }
                batch.Ranges.Add(new(batch.Points.Count, target));
                for (var i = 0; i < indices.Length; i += 3)
                {
                    batch.Indices.Add(start + indices[i]);
                    batch.Indices.Add(start + indices[i + (reverseWinding ? 2 : 1)]);
                    batch.Indices.Add(start + indices[i + (reverseWinding ? 1 : 2)]);
                }
            }
        }
        foreach (var (key, batch) in batches)
        {
            var bounds = AddSurface(key.UsesAlpha ? transparent : opaque, batch, key.Material, key.TwoSided);
            if (key.Terrain) terrainBounds.Union(bounds);
        }
        opaque.Freeze();
        transparent.Freeze();
        return (opaque, transparent, terrainBounds, triangleCount);
    }

    private static bool IsFoliage(string path) => path.Contains("tree", StringComparison.OrdinalIgnoreCase)
        || path.Contains("grass", StringComparison.OrdinalIgnoreCase) || path.Contains("plant", StringComparison.OrdinalIgnoreCase);

    private static Rect3D AddSurface(Model3DGroup group, SceneMesh mesh, DiffuseMaterial material, bool twoSided)
    {
        if (mesh.Indices.Count == 0) return Rect3D.Empty;
        var geometry = new MeshGeometry3D { Positions = new Point3DCollection(mesh.Points), TriangleIndices = new Int32Collection(mesh.Indices) };
        pickRanges.Add(geometry, mesh.Ranges.ToArray());
        groundIndices.GetOrCreateValue(group).Add(mesh, geometry, twoSided);
        if (mesh.Uv.Count != 0) geometry.TextureCoordinates = new PointCollection(mesh.Uv);
        if (mesh.Normals.Count != 0) geometry.Normals = new Vector3DCollection(mesh.Normals);
        group.Children.Add(new GeometryModel3D(geometry, material) { BackMaterial = twoSided ? material : null });
        return geometry.Bounds;
    }

    private static DiffuseMaterial GetSurface(GameTexture texture, GameMaterialAlphaMode alpha, byte cutoff,
        Dictionary<(string Path, GameMaterialAlphaMode Alpha, byte Cutoff), DiffuseMaterial> surfaces)
    {
        var key = (texture.Path, alpha, alpha == GameMaterialAlphaMode.Opaque ? (byte)0 : cutoff);
        if (surfaces.TryGetValue(key, out var material)) return material;
        material = PreviewSurfaceMaterial.Create(texture, alpha, key.Item3);
        surfaces.Add(key, material);
        return material;
    }

    private static DiffuseMaterial CreateMaterial(byte red, byte green, byte blue)
    {
        var material = new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(red, green, blue)));
        material.Freeze();
        return material;
    }

    private sealed class SceneProgress(Action<GameTerritoryGeometryBatch> publish) : IProgress<GameTerritoryGeometryBatch>
    {
        public void Report(GameTerritoryGeometryBatch value) => publish(value);
    }

    private sealed class SceneMesh
    {
        public List<VertexRange> Ranges { get; } = new();
        public List<Point3D> Points { get; } = new();
        public List<int> Indices { get; } = new();
        public List<Point> Uv { get; } = new();
        public List<Vector3D> Normals { get; } = new();
    }
}
