using System.Diagnostics;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace FFXIVPatchParser.Desktop;

public partial class MapPreview
{
    internal static Model3DGroup BuildLobbyGeometry(GameTerritoryGeometry geometry, CancellationToken token)
    {
        var batch = BuildSceneBatch(geometry.Instances, new(geometry.Models), new(geometry.Materials), new(), new(), token);
        var group = new Model3DGroup();
        group.Children.Add(batch.Opaque);
        group.Children.Add(batch.Transparent);
        group.Freeze();
        return group;
    }
}

public partial class ModelPreview
{
    private static readonly byte[] LobbySrgb = Enumerable.Range(0, 256).Select(value =>
    {
        var linear = value / 255d;
        var srgb = linear <= 0.0031308 ? linear * 12.92 : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
        return (byte)Math.Round(srgb * 255);
    }).ToArray();

    private static void WriteLobbyLightPixel(byte[] pixels, int i, Vector3 tint)
    {
        // WPF 使用源覆盖混合。提取亮度作为覆盖率，再还原源色，避免发光纹理被亮度重复衰减。
        var b = LobbySrgb[(byte)(pixels[i] * tint.Z)];
        var g = LobbySrgb[(byte)(pixels[i + 1] * tint.Y)];
        var r = LobbySrgb[(byte)(pixels[i + 2] * tint.X)];
        var coverage = Math.Max(b, Math.Max(g, r));
        pixels[i + 3] = (byte)(pixels[i + 3] * coverage / 255);
        if (coverage == 0) return;
        pixels[i] = (byte)(b * 255 / coverage);
        pixels[i + 1] = (byte)(g * 255 / coverage);
        pixels[i + 2] = (byte)(r * 255 / coverage);
    }

    private readonly ModelVisual3D lobbyVisual = new();
    private readonly Stopwatch lobbyClock = new();
    private CancellationTokenSource? lobbyRequest;
    private (int Frames, ItemEffectLayer[] Layers)[] lobbyEffects = [];
    private Task<ItemEffectLayer[]>? lobbyColors;
    private int lobbyFrame = -1;

    public async Task SetLobbyStageAsync(int number, CancellationToken token = default)
    {
        lobbyRequest?.Cancel();
        CompositionTarget.Rendering -= DrawLobby;
        IsVisibleChanged -= LobbyVisibilityChanged;
        lobbyVisual.Content = null;
        camera.SetSceneryDistance(0);
        lobbyEffects = [];
        lobbyColors = null;
        lobbyClock.Reset();
        lobbyFrame = -1;
        if (number == 0 || source is not { } game) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        lobbyRequest = request;
        try
        {
            var stage = await Task.Run(() =>
            {
                var data = game.ReadLobbyStage(number, request.Token);
                return (World: MapPreview.BuildLobbyGeometry(data.Geometry, request.Token), data.Effects);
            }, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(game, source)) return;
            var content = new Model3DGroup();
            content.Children.Add(stage.World);
            lobbyEffects = stage.Effects.Where(effect => effect.FrameCount > 0).Select(effect =>
                (effect.FrameCount, effect.Tracks.Select(track => CreateItemEffectLayer(track, null) with { SceneLight = true }).ToArray())).ToArray();
            foreach (var effect in lobbyEffects)
                foreach (var layer in effect.Layers) content.Children.Add(layer.Model);
            if (!ModelViewport.Children.Contains(lobbyVisual)) ModelViewport.Children.Insert(ModelViewport.Children.IndexOf(ModelVisual), lobbyVisual);
            lobbyVisual.Content = content;
            IsVisibleChanged += LobbyVisibilityChanged;
            SetLobbyVisibility();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested && !token.IsCancellationRequested) { }
        finally { if (ReferenceEquals(lobbyRequest, request)) lobbyRequest = null; }
    }

    private void LobbyVisibilityChanged(object sender, System.Windows.DependencyPropertyChangedEventArgs args) => SetLobbyVisibility();

    private void SetLobbyVisibility()
    {
        CompositionTarget.Rendering -= DrawLobby;
        lobbyClock.Stop();
        if (!IsVisible) return;
        lobbyClock.Start();
        CompositionTarget.Rendering += DrawLobby;
    }

    private void DrawLobby(object? sender, EventArgs args)
    {
        if (scene is not { } preview) return;
        var frame = (int)(lobbyClock.Elapsed.TotalSeconds * 30) * 2;
        if (lobbyColors is { IsCompleted: true } completed)
        {
            if (completed.Exception is { } error)
            {
                CompositionTarget.Rendering -= DrawLobby;
                SetModelStatus($"场景特效纹理更新失败 · {error.GetBaseException().Message}", error: true);
                lobbyColors = null;
                return;
            }
            foreach (var layer in completed.Result) ApplyItemEffectColor(layer);
            lobbyColors = null;
        }
        if (frame == lobbyFrame || lobbyColors != null) return;
        lobbyFrame = frame;
        var scale = preview.Scale;
        camera.SetSceneryDistance(4096 * scale);
        var transform = new Matrix3D(scale, 0, 0, 0, 0, scale, 0, 0, 0, 0, scale, 0,
            -preview.Center.X * scale, -preview.Center.Y * scale, -preview.Center.Z * scale, 1);
        if (lobbyVisual.Transform.Value != transform) lobbyVisual.Transform = new MatrixTransform3D(transform);
        var colors = new List<(ItemEffectLayer Layer, int Age)>();
        foreach (var effect in lobbyEffects)
            foreach (var layer in effect.Layers)
                UpdateItemEffectLayer(layer, Matrix4x4.Identity, frame % effect.Frames, 1, ViewCamera, pendingColors: colors);
        if (colors.Count > 0)
            lobbyColors = PrepareItemEffectColorsAsync(colors);
    }
}
