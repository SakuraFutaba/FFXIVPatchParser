using System.Diagnostics;
using System.IO;
using Vector3 = System.Numerics.Vector3;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace FFXIVPatchParser.Desktop;

public partial class MapPreview
{
    private CancellationTokenSource? riderRequest;
    private MapActor? mountActor, playerActor;
    private readonly Stopwatch riderClock = Stopwatch.StartNew();
    private readonly DispatcherTimer riderTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly MatrixTransform3D riderTransform = new();
    private readonly MatrixTransform3D seatTransform = new();
    private bool riderFramePending;
    private bool selectingMount;
    private enum RiderAction { Idle, Forward, Jump, Takeoff, JumpLoop, FlyIdle, FlyForward, Land, FlyLand }
    private RiderAction riderAction;
    private bool wasAirborne, wasFlying, riderMoving;
    private CharacterAppearancePreset? loadedAppearance;

    private async void SetRiderSource(LocalGameSource? game)
    {
        riderRequest?.Cancel();
        riderTimer.Stop();
        Loaded -= RiderLoaded;
        Unloaded -= RiderUnloaded;
        Loaded += RiderLoaded;
        Unloaded += RiderUnloaded;
        MapRiderSettings.AppearanceChanged -= RiderAppearanceChanged;
        if (game != null && IsLoaded) MapRiderSettings.AppearanceChanged += RiderAppearanceChanged;
        riderTimer.Tick -= AnimateRider;
        riderTimer.Tick += AnimateRider;
        RiderVisual.Content = null;
        mountActor = playerActor = null;
        RiderMount.ItemsSource = null;
        if (game == null) return;
        try
        {
            var catalogue = await game.ListNamedModelsAsync();
            if (source != game) return;
            var mounts = catalogue.Where(x => x.SourceSheet == "Mount").OrderBy(x => x.SourceRowId).Prepend(new NamedModelEntry("", "徒步", "Mount", 0, 0, 0, 0, 0, 0, "", "")).ToArray();
            RiderMount.ItemsSource = mounts;
            selectingMount = true;
            try { RiderMount.SelectedItem = mounts.FirstOrDefault(m => m.SourceRowId.ToString() == MapRiderSettings.Mount)
                ?? mounts.FirstOrDefault(m => m.SourceRowId == 1) ?? mounts.FirstOrDefault(); }
            finally { selectingMount = false; }
            camera.RiderMounted = RiderMount.SelectedItem is NamedModelEntry { SourceRowId: > 0 };
            RefreshRider();
        }
        catch (Exception ex) { if (source == game) RiderStatus.Text = ex.Message; }
    }

    private void RiderLoaded(object sender, RoutedEventArgs e)
    {
        MapRiderSettings.AppearanceChanged -= RiderAppearanceChanged;
        MapRiderSettings.AppearanceChanged += RiderAppearanceChanged;
        if (loadedAppearance != MapRiderSettings.Appearance) RefreshRider();
        else if (RiderVisual.Content != null) riderTimer.Start();
    }

    private void RiderUnloaded(object sender, RoutedEventArgs e)
    {
        MapRiderSettings.AppearanceChanged -= RiderAppearanceChanged;
        riderTimer.Stop();
    }

    private void RiderAppearanceChanged(object? sender, EventArgs e) => RefreshRider();

    private void RiderMountChanged(object sender, SelectionChangedEventArgs e)
    {
        if (selectingMount || RiderMount.SelectedItem is not NamedModelEntry entry) return;
        camera.RiderMounted = entry.SourceRowId != 0;
        try { MapRiderSettings.SaveMount(entry.SourceRowId.ToString()); }
        catch (Exception ex) { RiderStatus.Text = ex.Message; }
        RefreshRider();
    }

    private void RiderVisibilityChanged(object sender, RoutedEventArgs e)
    {
        if (RiderVisual == null || RiderMount == null) return;
        RefreshRider();
    }

    private async void RefreshRider()
    {
        riderRequest?.Cancel();
        riderTimer.Stop();
        RiderVisual.Content = null;
        mountActor = playerActor = null;
        if (source is not { } game || RiderVisible.IsChecked != true || RiderMount.SelectedItem is not NamedModelEntry mount) return;
        using var pending = new CancellationTokenSource();
        riderRequest = pending;
        var token = pending.Token;
        try
        {
            RiderStatus.Text = mount.SourceRowId == 0 ? "正在加载徒步角色…" : "正在加载角色与坐骑…";
            loadedAppearance = MapRiderSettings.Appearance;
            var preset = loadedAppearance;
            var models = await Task.Run(() => (Mount: mount.SourceRowId == 0 ? null : mount.ModelType == 2 ? game.ReadDemiHumanPreview(mount, token)
                : game.ReadModelPreview(mount.Path, game.ResolveNamedModelMaterialVariant(mount, token), token), Player: ReadRider(game, preset, token)), token);
            token.ThrowIfCancellationRequested();
            var animal = models.Mount == null ? null : new MapActor(models.Mount);
            var human = new MapActor(models.Player);
            var group = new Model3DGroup();
            if (animal != null) group.Children.Add(animal.Group);
            group.Children.Add(human.Group);
            if (animal?.Group.Bounds is { } bounds)
                human.Group.Transform = new TranslateTransform3D(0, bounds.Y + bounds.SizeY * 0.68, 0);
            mountActor = animal;
            playerActor = human;
            RiderVisual.Content = group;
            var directory = GodbertAnimationSettings.ReadDirectory();
            if (directory == null) { RiderStatus.Text = "静态预览 · 尚未配置动作解码库"; return; }
            var code = preset?.Code ?? "c0101";
            var ownerPath = string.Join("/", mount.Path.Split('/').Take(3));
            var mountFolder = $"{ownerPath}/animation/a0001/bt_common/resident/";
            var riderFolder = $"chara/human/{code}/animation/a0001/bt_common/resident/";
            var mountFiles = new[] { "mount", mount.ModelType == 2 ? "demihuman" : "monster", "idle" }.Select(n => mountFolder + n + ".pap");
            var riderFiles = animal == null ? new[] { riderFolder + "move_a.pap", riderFolder + "idle.pap" }
                : game.FindMountedRiderAnimationPaths(models.Player.Path, mount.Path.Split('/')[2], token);
            async Task<string?> LoadActions(MapActor? actor, IEnumerable<string> paths, string label, bool mountedRider)
            {
                if (actor == null) return null;
                try { await actor.Load(game, paths, directory, mountedRider, token); }
                catch (Exception ex) when (!token.IsCancellationRequested) { return label + "：" + ex.Message; }
                return null;
            }

            riderTimer.Start();
            var warnings = await Task.WhenAll(LoadActions(animal, mountFiles, "坐骑", false),
                LoadActions(human, riderFiles, animal == null ? "角色" : "骑手", animal != null));
            token.ThrowIfCancellationRequested();
            if (riderFiles.Count == 0 && animal?.SeatConcealsRider == true)
            {
                // 部分封闭载具把 n_mount 缩到 1%，只显示本体，仍照常播放坐骑动作。
                group.Children.Remove(human.Group);
                warnings[1] = null;
            }
            RiderStatus.Text = string.Join(" · ", warnings.OfType<string>());
            AnimateRider(null, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) RiderStatus.Text = ex.Message; }
        finally { if (riderRequest == pending) riderRequest = null; }
    }

    private static GameModelPreview ReadRider(LocalGameSource game, CharacterAppearancePreset? preset, CancellationToken token)
    {
        if (preset == null || game.ReadCharacterPalette(preset.Code, token) is not { } palette)
            return game.ReadCharacterPreview(preset?.Code ?? "c0101", token: token);
        var tribe = palette.Tribes.First(t => t.Id == preset.Tribe);
        var colors = new GameCharacterColors(tribe.Skin[preset.SkinColor].Color, tribe.Hair[preset.HairColor].Color,
            preset.Highlights is byte h ? palette.Highlights[h].Color : null, palette.Eyes[preset.EyeColor].Color);
        var face = tribe.Faces.FirstOrDefault(f => f.Label.StartsWith($"脸型 {preset.Face}（", StringComparison.Ordinal));
        var hair = game.ListCharacterPartOptions(preset.Code, token).FirstOrDefault(p => p.Slot == "hir" && p.Path.Contains($"/h{preset.Hair:D4}/"));
        return game.ReadCharacterPreview(preset.Code, colors, new[] { face, hair }.OfType<GameCharacterPartOption>().ToArray(), token: token);
    }

    private void SetRiderPose(Vector3 position, double yaw, bool moving)
    {
        riderMoving = moving;
        UpdateRiderAction(moving);
        var pose = Matrix3D.Identity;
        pose.Rotate(new Quaternion(new Vector3D(0, 1, 0), yaw * 180 / Math.PI));
        pose.Translate(new Vector3D(position.X, position.Y, position.Z));
        riderTransform.Matrix = pose;
        if (RiderVisual.Transform != riderTransform) RiderVisual.Transform = riderTransform;
    }

    private void UpdateRiderAction(bool moving)
    {
        var airborne = camera.RiderAirborne || camera.RiderFlying;
        var next = airborne && !wasAirborne ? (camera.RiderFlying ? RiderAction.Takeoff : RiderAction.Jump)
            : !airborne && wasAirborne ? (wasFlying ? RiderAction.FlyLand : RiderAction.Land)
            : PlayOnce(riderAction) && riderClock.Elapsed.TotalSeconds < ((mountActor ?? playerActor)?.Duration(riderAction) ?? 0.22) ? riderAction
            : camera.RiderFlying ? (moving ? RiderAction.FlyForward : RiderAction.FlyIdle)
            : airborne ? RiderAction.JumpLoop : moving ? RiderAction.Forward : RiderAction.Idle;
        if (next != riderAction) riderClock.Restart();
        riderAction = next;
        wasAirborne = airborne;
        wasFlying = camera.RiderFlying;
    }

    private static bool PlayOnce(RiderAction action) =>
        action is RiderAction.Takeoff or RiderAction.Jump or RiderAction.Land or RiderAction.FlyLand;

    private async void AnimateRider(object? sender, EventArgs e)
    {
        if (riderFramePending || !MapSurface.IsVisible || sceneBounds.IsEmpty || playerActor is not { } human) return;
        UpdateRiderAction(riderMoving);
        var elapsed = riderClock.Elapsed.TotalSeconds;
        var animal = mountActor;
        var action = riderAction;
        var animalFrame = animal?.SelectFrame(elapsed, action);
        var humanFrame = human.SelectFrame(elapsed, action);
        if (animalFrame == null && humanFrame == null) return;
        riderFramePending = true;
        try
        {
            var (mountPose, riderPose) = await Task.Run(() => (animalFrame?.Prepare(), humanFrame?.Prepare()));
            if (playerActor != human || mountActor != animal || riderAction != action || !MapSurface.IsVisible) return;
            if (mountPose != null && animal != null)
            {
                animal.Apply(mountPose);
                if (mountPose.Seat is { } m)
                {
                    seatTransform.Matrix = new(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
                        m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);
                    if (human.Group.Transform != seatTransform) human.Group.Transform = seatTransform;
                }
            }
            if (riderPose != null) human.Apply(riderPose);
        }
        catch (Exception ex)
        {
            if (playerActor != human) return;
            riderTimer.Stop();
            RiderStatus.Text = "无法绘制骑乘动作 · " + ex.Message;
        }
        finally { riderFramePending = false; }
    }

    private sealed class MapActor
    {
        private readonly GameModelPreview model;
        private readonly List<MeshGeometry3D> meshes = [];
        private readonly Dictionary<RiderAction, (ModelAnimationClip Clip, LocalGameSource.ModelSkinningBinding Binding)> actions = [];
        public Model3DGroup Group { get; } = new();
        public bool SeatConcealsRider =>
            actions.TryGetValue(RiderAction.Idle, out var idle) &&
            idle.Clip.GetBoneTransform("n_mount", 0) is { } seat &&
            System.Numerics.Matrix4x4.Decompose(seat, out var scale, out _, out _) &&
            Math.Max(Math.Abs(scale.X), Math.Max(Math.Abs(scale.Y), Math.Abs(scale.Z))) is > 0 and <= 0.02f;

        public MapActor(GameModelPreview model)
        {
            this.model = model;
            var materials = model.Materials.Select(m => (m.SurfaceTexture ?? m.DiffuseTexture) is { } texture
                ? PreviewSurfaceMaterial.Create(texture, m.AlphaMode, PreviewSurfaceMaterial.CutoffByte(m)) : null).ToArray();
            foreach (var mesh in model.Meshes)
            {
                var geometry = new MeshGeometry3D { Positions = Points(mesh.Positions), TriangleIndices = new Int32Collection(mesh.TriangleIndices),
                    TextureCoordinates = new PointCollection(mesh.TextureCoordinates.Select(v => new Point(v.X, v.Y))) };
                meshes.Add(geometry);
                var material = materials.ElementAtOrDefault(mesh.MaterialIndex) ?? new DiffuseMaterial(Brushes.Gray);
                Group.Children.Add(new GeometryModel3D(geometry, material) { BackMaterial = material });
            }
        }

        private static Point3DCollection Points(Vector3[] points) => new(points.Select(v => new Point3D(v.X, v.Y, v.Z)));

        public async Task Load(LocalGameSource game, IEnumerable<string> paths, string directory, bool rider, CancellationToken token)
        {
            var prefix = rider ? "cbnm_mt_" : "cbnm_";
            var slots = new List<(string Path, GameAnimationSlot Slot)>();
            foreach (var path in paths)
            {
                try { slots.AddRange(game.ReadAnimationMetadata(path, token).Slots.Select(slot => (path, slot))); }
                catch (FileNotFoundException) { continue; }
            }
            (RiderAction Action, string[] Names)[] requested =
            [
                (RiderAction.Idle, [prefix + "id0", "cbnm_fmt_id0"]),
                (RiderAction.Forward, [prefix + "02f_lp0", prefix + "01f_lp0"]),
                (RiderAction.Takeoff, ["cbnm_fmt_takeoff"]),
                (RiderAction.Jump, ["cbnm_jump_1"]),
                (RiderAction.JumpLoop, [rider ? "cbnm_mt_jump_lp0" : "cbnm_jump_2"]),
                (RiderAction.Land, ["cbnm_jump_3"]),
                (RiderAction.FlyIdle, ["cbnm_fmt_id0"]),
                (RiderAction.FlyForward, ["cbnm_fmt_02f_lp0", "cbnm_fmt_01f_lp0", "cbnm_fmt_glide_lp"]),
                (RiderAction.FlyLand, ["cbnm_fmt_landing"])
            ];
            NotSupportedException? incompatibleSkeleton = null;
            var bindings = new Dictionary<(string Path, int Slot), (ModelAnimationClip, LocalGameSource.ModelSkinningBinding)>();
            var rejected = new HashSet<(string Path, int Slot)>();
            foreach (var (action, names) in requested)
            foreach (var (path, slot) in names.SelectMany(name => slots.Where(candidate => candidate.Slot.Name == name)))
            {
                var key = (path, slot.Index);
                if (rejected.Contains(key)) continue;
                if (!bindings.TryGetValue(key, out var animation))
                {
                    try
                    {
                        var clip = await game.BakeModelAnimationAsync(model.Path, path, slot.Index, directory, token, 60, faceModelPath: model.FaceModelPath);
                        animation = (clip, LocalGameSource.CreateModelSkinningBinding(model, clip));
                    }
                    catch (NotSupportedException ex) when (rider && !token.IsCancellationRequested)
                    {
                        incompatibleSkeleton = ex;
                        rejected.Add(key);
                        continue;
                    }
                    bindings.Add(key, animation);
                }
                actions[action] = animation;
                break;
            }
            if (!actions.ContainsKey(RiderAction.Idle))
                throw new InvalidDataException(incompatibleSkeleton?.Message ?? "缺少可播放的待机动作。", incompatibleSkeleton);
        }

        private (ModelAnimationClip Clip, LocalGameSource.ModelSkinningBinding Binding)? FindAction(RiderAction state)
        {
            if (actions.TryGetValue(state, out var action)) return action;
            var fallback = state switch
            {
                RiderAction.Takeoff => actions.ContainsKey(RiderAction.Jump) ? RiderAction.Jump : RiderAction.FlyIdle,
                RiderAction.FlyLand => RiderAction.Land,
                // 部分坐骑只有飞行前进和地面待机的骑手轨道，优先复用同一坐骑的移动姿势。
                RiderAction.Forward => RiderAction.FlyForward,
                RiderAction.FlyForward => RiderAction.Forward,
                _ => RiderAction.Idle
            };
            return actions.TryGetValue(fallback, out action) || actions.TryGetValue(RiderAction.Idle, out action) ? action : null;
        }

        public double? Duration(RiderAction state)
        {
            var fallback = state switch
            {
                RiderAction.Takeoff => RiderAction.Jump,
                RiderAction.FlyLand => RiderAction.Land,
                _ => state
            };
            return actions.TryGetValue(state, out var action) || actions.TryGetValue(fallback, out action)
                ? (double)action.Clip.Frames.Length / action.Clip.FramesPerSecond : null;
        }

        private ModelAnimationClip? lastClip;
        private int lastFrame;
        public Frame? SelectFrame(double time, RiderAction state)
        {
            if (FindAction(state) is not { } action) return null;
            var sample = (int)(time * action.Clip.FramesPerSecond);
            var length = action.Clip.Frames.Length;
            if (length == 0) return null;
            var frame = PlayOnce(state) ? Math.Min(sample, length - 1) : sample % length;
            return lastClip == action.Clip && lastFrame == frame ? null : new(action.Clip, action.Binding, frame);
        }

        public void Apply(Pose pose)
        {
            for (var i = 0; i < pose.Positions.Length; i++) meshes[i].Positions = pose.Positions[i];
            lastClip = pose.Clip;
            lastFrame = pose.Index;
        }

        public sealed record Frame(ModelAnimationClip Clip, LocalGameSource.ModelSkinningBinding Binding, int Index)
        {
            public Pose Prepare()
            {
                var meshes = Binding.SkinFrame(Index);
                var positions = new Point3DCollection[meshes.Length];
                for (var i = 0; i < meshes.Length; i++)
                {
                    positions[i] = Points(meshes[i]);
                    positions[i].Freeze();
                }
                return new(Clip, Index, positions, Clip.GetBoneTransform("n_mount", Index));
            }
        }

        public sealed record Pose(ModelAnimationClip Clip, int Index, Point3DCollection[] Positions, System.Numerics.Matrix4x4? Seat);
    }
}

