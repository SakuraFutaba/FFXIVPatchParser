using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Media.Imaging;

namespace FFXIVPatchParser.Desktop;

public partial class ModelPreview
{
    private readonly Stopwatch itemEffectClock = new();
    private CancellationTokenSource? itemEffectRequest;
    private ItemEffectInstance[] itemEffects = [];
    private int lastItemEffectFrame = -1;

    internal sealed record ItemEffectLayer(AvfxTrack Track, GeometryModel3D Model, ImageBrush Brush, MatrixTransform3D Transform,
        GameEffectAttachment? Attachment)
    {
        public Matrix3x2[] UvTransforms { get; } = new Matrix3x2[Track.TextureStages.Length];
        public byte[]? Pixels { get; set; }
        public bool SceneLight { get; init; }
        public Vector3? Tint { get; set; }
    }
    private sealed record ItemEffectSource(GameItemEffect Effect, GameEquippedItemEffect? Equipped);
    private sealed record ItemEffectInstance(GameEquippedItemEffect? Equipped, int FrameCount, ItemEffectLayer[] Layers,
        int FirstFrame, bool FadeOut);

    private void BeginItemEffects(LocalGameSource game, GameCharacterPartOption option) => BeginItemEffects(token =>
    {
        var standalone = game.ReadItemEffect(option, token);
        return standalone == null ? [] : [new(standalone, null)];
    });

    private void BeginEquippedItemEffects(LocalGameSource game, IReadOnlyList<GameEquippedItemEffect> equipped)
    {
        if (equipped.Count == 0)
        {
            ResetItemEffects();
            return;
        }
        var decoder = GodbertAnimationSettings.ReadDirectory();
        BeginItemEffects(token =>
        {
            var effects = new List<ItemEffectSource>();
            foreach (var item in equipped)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (game.ReadEquippedItemEffect(item, decoder, token) is { } effect)
                        effects.Add(new(effect, item));
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or TimeoutException)
                {
                    Debug.WriteLine(ex);
                }
            }
            return effects;
        });
    }

    private async void BeginItemEffects(Func<CancellationToken, IReadOnlyList<ItemEffectSource>> load)
    {
        var clockFrame = (int)(itemEffectClock.Elapsed.TotalSeconds * 30) * 2;
        static (string Slot, string Path, int? Subset) Identity(GameEquippedItemEffect item) =>
            (item.Option.Slot, item.Option.Path, item.Option.ImcSubset);
        var existing = itemEffects.Where(effect => effect.Equipped != null && !effect.FadeOut)
            .ToDictionary(effect => Identity(effect.Equipped!), effect => (clockFrame + effect.FirstFrame) % effect.FrameCount);
        ResetItemEffects();
        if (scene is not { } shown) return;
        using var request = new CancellationTokenSource();
        itemEffectRequest = request;
        var token = request.Token;
        try
        {
            var effects = await Task.Run(() => load(token), token);
            token.ThrowIfCancellationRequested();
            if (effects.Count == 0 || !ReferenceEquals(scene, shown)) return;
            var group = new Model3DGroup();
            var records = new List<ItemEffectInstance>();
            var labels = new List<string>();
            foreach (var (effect, equipped) in effects)
            {
                var firstFrame = 0;
                var continuing = equipped != null && existing.TryGetValue(Identity(equipped), out firstFrame);
                var fade = equipped is { Sheathed: true } && continuing;
                var tracks = effect.Preview.Tracks.Take(48).ToArray();
                labels.Add($"{effect.Path} · AVFX {tracks.Length} 条轨道 · {effect.Preview.SkippedTracks + effect.Preview.Tracks.Count - tracks.Length} 条未显示");
                if (equipped is { Sheathed: true } && !fade || effect.Preview.FrameCount <= 0 || tracks.Length == 0) continue;
                var layers = tracks.Select(track => CreateItemEffectLayer(track, track.ItemAnchorId is { } id
                    ? effect.Attachments.GetValueOrDefault(id) : equipped?.WeaponAttachment)).ToArray();
                records.Add(new(equipped, effect.Preview.FrameCount, layers, firstFrame, fade));
                foreach (var layer in layers) group.Children.Add(layer.Model);
            }
            itemEffects = records.ToArray();
            ItemEffectVisual.Content = group;
            ModelGeometryInfo.ToolTip = string.Join(Environment.NewLine, ModelGeometryInfo.ToolTip as string, string.Join(Environment.NewLine, labels)).TrimStart();
            UpdateItemEffects(this, EventArgs.Empty);
            SetItemEffectVisibility();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                ModelGeometryInfo.ToolTip = string.Join(Environment.NewLine, ModelGeometryInfo.ToolTip as string, $"无法预览装备光效 · {ex.Message}").TrimStart();
        }
        finally { if (ReferenceEquals(itemEffectRequest, request)) itemEffectRequest = null; }
    }

    internal static ItemEffectLayer CreateItemEffectLayer(AvfxTrack track, GameEffectAttachment? attachment)
    {
        var geometry = new MeshGeometry3D();
        if (track.Model is { } model)
        {
            geometry.Positions = new(model.Positions.Select(p => new Point3D(p.X, p.Y, p.Z)));
            geometry.TextureCoordinates = new(model.TextureCoordinates.Select(uv => new Point(uv.X, uv.Y)));
            geometry.TriangleIndices = new(model.TriangleIndices);
        }
        else
        {
            geometry.Positions = new([new(-.5, .5, 0), new(.5, .5, 0), new(.5, -.5, 0), new(-.5, -.5, 0)]);
            geometry.TextureCoordinates = new([new(0, 0), new(1, 0), new(1, 1), new(0, 1)]);
            geometry.TriangleIndices = new([0, 1, 2, 0, 2, 3]);
        }
        geometry.Freeze();
        var brush = new ImageBrush { Opacity = 0, Stretch = Stretch.Fill };
        var surface = new EmissiveMaterial(brush);
        var transform = new MatrixTransform3D();
        return new(track, new GeometryModel3D(geometry, surface) { BackMaterial = surface, Transform = transform }, brush, transform, attachment);
    }

    private static bool PrepareItemEffectColor(ItemEffectLayer layer, int age)
    {
        var track = layer.Track;
        var color = Vector3.Clamp(track.Color.SampleVector(age), Vector3.Zero, Vector3.One);
        var tint = new Vector3(MathF.Round(color.X * 255), MathF.Round(color.Y * 255), MathF.Round(color.Z * 255));
        var changed = layer.Tint != tint;
        if (track.UvSampling != null)
        {
            for (var i = 0; i < track.TextureStages.Length; i++)
            {
                var stage = track.TextureStages[i];
                var scale = stage.Scale.Sample(age);
                var scroll = stage.Scroll.Sample(age);
                var center = new Vector2(.5f);
                var transform = Matrix3x2.CreateScale(scale.X, scale.Y, center)
                    * Matrix3x2.CreateRotation(stage.Rotation.Sample(age), center)
                    * Matrix3x2.CreateTranslation(scroll.X, scroll.Y);
                changed |= transform != layer.UvTransforms[i];
                layer.UvTransforms[i] = transform;
            }
        }
        if (!changed) return false;
        layer.Tint = tint;
        tint /= 255;
        var pixels = layer.Pixels ??= new byte[track.Texture.Bgra32.Length];
        if (track.UvSampling is { } map)
        {
            for (var i = 0; i < track.TextureStages.Length; i++)
            {
                var stage = track.TextureStages[i];
                var coords = map.Coordinates[stage.Set];
                if (coords.Length == 0) coords = map.Coordinates[0];
                var source = stage.Image.Bgra32;
                var transform = layer.UvTransforms[i];
                void DrawRange(int start, int end)
                {
                    for (var index = start; index < end; index++)
                    {
                        var uv = Vector2.Transform(coords[index], transform);
                        var x = TextureCoordinate(uv.X, stage.BorderU, stage.Image.Width);
                        var y = TextureCoordinate(uv.Y, stage.BorderV, stage.Image.Height);
                        var offset = 4 * (y * stage.Image.Width + x);
                        var target = index * 4;
                        var alpha = source[offset + 3];
                        if (stage.ColorToAlpha)
                            alpha = (byte)(alpha * Math.Max(source[offset], Math.Max(source[offset + 1], source[offset + 2])) / 255);
                        for (var channel = 0; channel < 3; channel++)
                        {
                            var value = source[offset + channel];
                            var previous = pixels[target + channel];
                            pixels[target + channel] = i == 0 ? value : (byte)(stage.ColorMode switch
                            {
                                1 => Math.Min(previous + value, 255),
                                2 => Math.Max(previous - value, 0),
                                3 => Math.Max(previous, value),
                                4 => Math.Min(previous, value),
                                _ => previous * value / 255
                            });
                        }
                        var previousAlpha = pixels[target + 3];
                        pixels[target + 3] = i == 0 ? alpha : (byte)(stage.AlphaMode switch
                        {
                            1 => Math.Max(previousAlpha, alpha),
                            2 => Math.Min(previousAlpha, alpha),
                            3 => previousAlpha,
                            _ => previousAlpha * alpha / 255
                        });
                    }
                }
                const int chunk = 8192;
                if (coords.Length < chunk * 2) DrawRange(0, coords.Length);
                else Parallel.For(0, (coords.Length + chunk - 1) / chunk, part =>
                    DrawRange(part * chunk, Math.Min((part + 1) * chunk, coords.Length)));
            }
            for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)(pixels[i] * map.VertexBgra[i] / 255);
        }
        else track.Texture.Bgra32.CopyTo(pixels, 0);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var intensity = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2]));
            if (layer.SceneLight && track.DrawMode is 2 or 4 or 10 or 12)
            {
                WriteLobbyLightPixel(pixels, i, tint);
                continue;
            }
            if (track.UvSampling == null && track.ColorToAlpha || track.DrawMode is 2 or 4 or 10 or 12)
                pixels[i + 3] = (byte)(pixels[i + 3] * intensity / 255);
            pixels[i] = (byte)(pixels[i] * tint.Z);
            pixels[i + 1] = (byte)(pixels[i + 1] * tint.Y);
            pixels[i + 2] = (byte)(pixels[i + 2] * tint.X);
        }
        return true;
    }

    internal static Task<ItemEffectLayer[]> PrepareItemEffectColorsAsync(IReadOnlyList<(ItemEffectLayer Layer, int Age)> colors)
        => Task.Run(() => colors.Where(item => PrepareItemEffectColor(item.Layer, item.Age)).Select(item => item.Layer).ToArray());

    internal static void ApplyItemEffectColor(ItemEffectLayer layer)
    {
        var track = layer.Track;
        var pixels = layer.Pixels!;
        var bitmap = layer.Brush.ImageSource as WriteableBitmap;
        if (bitmap == null)
        {
            bitmap = new WriteableBitmap(track.Texture.Width, track.Texture.Height, 96, 96, PixelFormats.Bgra32, null);
            layer.Brush.ImageSource = bitmap;
        }
        bitmap.WritePixels(new Int32Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight), pixels, bitmap.PixelWidth * 4, 0);
    }

    private static int TextureCoordinate(float coordinate, int border, int size)
    {
        var u = border switch
        {
            0 => coordinate - MathF.Floor(coordinate),
            2 => 1 - MathF.Abs(coordinate - 2 * MathF.Floor(coordinate / 2) - 1),
            _ => Math.Clamp(coordinate, 0, 1)
        };
        return Math.Min((int)(u * size), size - 1);
    }

    private void SetItemEffectVisibility()
    {
        CompositionTarget.Rendering -= UpdateItemEffects;
        itemEffectClock.Stop();
        if (!IsVisible || itemEffects.Length == 0) return;
        itemEffectClock.Start();
        CompositionTarget.Rendering += UpdateItemEffects;
    }

    private void ResetItemEffects()
    {
        itemEffectRequest?.Cancel();
        CompositionTarget.Rendering -= UpdateItemEffects;
        itemEffectClock.Reset();
        lastItemEffectFrame = -1;
        itemEffects = [];
        if (ItemEffectVisual != null) ItemEffectVisual.Content = null;
    }

    private void UpdateItemEffects(object? sender, EventArgs e)
    {
        if (scene is not { } preview || itemEffects.Length == 0) return;
        var seconds = itemEffectClock.Elapsed.TotalSeconds;
        var elapsed = (int)(seconds * 30) * 2;
        if (elapsed == lastItemEffectFrame) return;
        lastItemEffectFrame = elapsed;
        var normalization = Matrix4x4.CreateTranslation(-(float)preview.Center.X, -(float)preview.Center.Y, -(float)preview.Center.Z)
            * Matrix4x4.CreateScale((float)preview.Scale);
        foreach (var effect in itemEffects)
        {
            var frame = (elapsed + effect.FirstFrame) % effect.FrameCount;
            var visibility = effect.FadeOut ? Math.Max(0, 1 - seconds / .25) : 1;
            foreach (var layer in effect.Layers) UpdateItemEffectLayer(layer, normalization, frame, visibility);
        }
        if (seconds >= .25 && itemEffects.All(effect => effect.FadeOut)) ResetItemEffects();
    }

    private void UpdateItemEffectLayer(ItemEffectLayer layer, Matrix4x4 normalization, int frame, double visibility)
        => UpdateItemEffectLayer(layer, normalization, frame, visibility, ViewCamera,
            layer.Attachment is { } attachment && lastFrame >= 0 ? playbackClip?.GetBoneTransform(attachment.Bone, lastFrame) : null);

    internal static void UpdateItemEffectLayer(ItemEffectLayer layer, Matrix4x4 normalization, int frame,
        double visibility, PerspectiveCamera viewCamera, Matrix4x4? current = null, List<(ItemEffectLayer Layer, int Age)>? pendingColors = null)
    {
        var track = layer.Track;
        var latest = Math.Min(frame, track.Stop - 1);
        if (latest < track.Start || visibility == 0) { layer.Brush.Opacity = 0; return; }
        int birthOffset;
        if (track.SingleBirth) birthOffset = 0;
        else if (track.BirthOffsets is { } births)
        {
            var index = Array.BinarySearch(births, latest - track.Start);
            if (index < 0) index = ~index - 1;
            if (index < 0) { layer.Brush.Opacity = 0; return; }
            birthOffset = births[index];
        }
        else birthOffset = (latest - track.Start) / track.Interval * track.Interval;
        var birth = track.Start + birthOffset;
        var age = frame - birth;
        if (age >= track.Lifetime) { layer.Brush.Opacity = 0; return; }
        if (pendingColors != null) pendingColors.Add((layer, age));
        else if (PrepareItemEffectColor(layer, age)) ApplyItemEffectColor(layer);
        var opacity = track.Alpha.Sample(age) * (track.AlphaScale?.Sample(age) ?? 1);
        var scale = track.EmitterScale.Sample(birth - track.Start) * track.Scale.Sample(age);
        scale *= new Vector3(track.SimpleScale, 1);
        if (track.AtlasColumns > 1 || track.AtlasRows > 1)
        {
            var cell = track.AtlasInterval > 0 ? age / track.AtlasInterval % (track.AtlasColumns * track.AtlasRows) : 0;
            layer.Brush.Viewbox = new Rect((double)(cell % track.AtlasColumns) / track.AtlasColumns,
                (double)(cell / track.AtlasColumns) / track.AtlasRows, 1d / track.AtlasColumns, 1d / track.AtlasRows);
        }
        var translation = track.EmitterPosition.Sample(birth - track.Start) + track.Position.Sample(age);
        var rotation = track.Rotation.Sample(age);
        var transform = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationX(rotation.X)
            * Matrix4x4.CreateRotationY(rotation.Y) * Matrix4x4.CreateRotationZ(rotation.Z);
        var anchor = track.Anchor;
        if (layer.Attachment is { } attachment)
        {

            anchor *= current is { } bone ? attachment.Offset * bone : attachment.Reference;
        }
        if (track.Model == null)
        {
            var direction = viewCamera.LookDirection;
            var up = viewCamera.UpDirection;
            var facing = new Vector3((float)-direction.X, (float)-direction.Y, (float)-direction.Z);
            transform *= Matrix4x4.CreateWorld(Vector3.Zero, -Vector3.Normalize(facing), new((float)up.X, (float)up.Y, (float)up.Z));
            transform *= Matrix4x4.CreateTranslation(Vector3.Transform(translation, anchor));
        }
        else transform *= Matrix4x4.CreateTranslation(translation) * anchor;
        var m = transform * normalization;
        layer.Transform.Matrix = new(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);
        layer.Brush.Opacity = Math.Clamp(opacity * visibility, 0, 1);
    }
}
