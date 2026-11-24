using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

public partial class ModelPreview
{
    private sealed record PosedMesh(Point3DCollection Positions, Vector3DCollection? Normals);

    private readonly Stopwatch playbackTime = new();
    private CancellationTokenSource? playbackBake;
    private Task playbackPreparation = Task.CompletedTask;
    private bool resumePlaybackOnShow;
    private GameAnimationMetadata? loadedAction;
    private ModelAnimationClip? playbackClip;
    private MeshGeometry3D[]? animatedGeometry;
    private int lastFrame = -1;
    private PosedMesh[][]? poseCache;
    private bool framePending;
    private LocalGameSource.ModelSkinningBinding? skinningBinding;
    private readonly Dictionary<int, PosedMesh[]> recentPoses = new();
    private readonly Queue<int> recentPoseOrder = new();
    private int recentPoseLimit;
    private double playbackOffset;
    private bool updatingPosition;
    private double lastTimeLabelPosition = double.NegativeInfinity;
    private int playbackGeneration;
    private bool settingPlaybackSlots;
    private double? renderClockOrigin;
    private bool loopPlayback = true;

    private async void PlaybackSlotChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PlaybackStart == null) return;
        StopPlayback();
        PlaybackStatus.Text = "";
        if (!settingPlaybackSlots && IsVisible && PlaybackSlot.SelectedItem is GameAnimationSlot)
            await StartPlaybackAsync();
    }

    private void UpdatePlaybackControls()
    {
        PlaybackStart.IsEnabled = scene != null && loadedAction != null && PlaybackSlot.SelectedItem is GameAnimationSlot && playbackBake == null;
        PlaybackStop.IsEnabled = playbackBake != null || playbackClip != null;
        PlaybackStart.IsPlaying = playbackClip != null && playbackTime.IsRunning;
    }

    private async void PlayAnimation(object sender, RoutedEventArgs e)
    {
        if (playbackClip != null)
        {
            if (playbackTime.IsRunning)
            {
                playbackTime.Stop();
                CompositionTarget.Rendering -= PlaybackTick;
                UpdatePlaybackPosition(PlaybackPosition.Value);
                UpdatePlaybackStatus("已暂停");
            }
            else
            {
                playbackOffset = !loopPlayback && PlaybackPosition.Value >= playbackClip.Duration ? 0 : PlaybackPosition.Value;
                RunPlaybackWhenVisible(running: true);
                UpdatePlaybackStatus(loopPlayback ? "循环播放" : "单次播放");
            }
            UpdatePlaybackControls();
            return;
        }
        await StartPlaybackAsync();
    }

    private Task StartPlaybackAsync(double position = 0, bool running = true, bool loop = true, bool frameIdle = false)
        => playbackPreparation = PreparePlaybackAsync(position, running, loop, frameIdle);

    private async Task PreparePlaybackAsync(double position, bool running, bool loop, bool frameIdle)
    {
        if (source is not { } game || scene is not { } preview || loadedAction is not { } action ||
            PlaybackSlot.SelectedItem is not GameAnimationSlot slot) return;
        StopPlayback();
        loopPlayback = loop;
        using var pending = new CancellationTokenSource();
        playbackBake = pending;
        UpdatePlaybackControls();
        try
        {
            var directory = GodbertAnimationSettings.ReadDirectory();
            if (directory == null)
            {
                PlaybackStatus.Text = "请在设置中选择 Godbert 安装目录。";
                return;
            }
            if (preview.Vertices > 100_000)
            {
                PlaybackStatus.Text = "模型超过实时蒙皮的 10 万顶点预览上限。";
                return;
            }
            PlaybackStatus.Text = "正在用 Godbert 采样动作…";
            var clip = await BakePlaybackAsync(game, preview, action, slot, directory, loop, pending.Token);
            pending.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(scene, preview) || !ReferenceEquals(loadedAction, action)) return;
            // 先计算起播位置的姿势，后续按实际显示的帧填充缓存。
            var cacheAllFrames = (EstimatePoseBytes(preview)) * clip.Frames.Length <= 64L * 1024 * 1024;
            PlaybackStatus.Text = "正在准备动作帧…";
            var offset = Math.Clamp(position, 0, clip.Duration);
            var firstFrame = Math.Clamp((int)(offset * clip.FramesPerSecond), 0, clip.Frames.Length - 1);
            var (binding, firstPose, idleBounds) = await Task.Run(() =>
            {
                var skinning = LocalGameSource.CreateModelSkinningBinding(preview.SourceModel, clip);
                pending.Token.ThrowIfCancellationRequested();
                var pose = PreparePose(preview, clip, firstFrame, skinning);
                var bounds = Rect3D.Empty;
                if (frameIdle)
                {
                    var count = Math.Min(7, clip.Frames.Length);
                    for (var sample = 0; sample < count; sample++)
                    {
                        pending.Token.ThrowIfCancellationRequested();
                        var frame = sample * (clip.Frames.Length - 1) / Math.Max(1, count - 1);
                        var sampled = frame == firstFrame ? pose : PreparePose(preview, clip, frame, skinning);
                        foreach (var mesh in sampled)
                            foreach (var point in mesh.Positions) bounds.Union(point);
                    }
                }
                return (skinning, pose, bounds);
            }, pending.Token);
            pending.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(scene, preview) || !ReferenceEquals(loadedAction, action)) return;
            PrepareAnimatedGeometry(preview);
            playbackClip = clip;
            if (!idleBounds.IsEmpty)
            {
                idleBounds = ModelVisual.Transform.TransformBounds(idleBounds);
                camera.SetBounds(idleBounds, idleBounds, preview.Path.StartsWith("character:", StringComparison.Ordinal));
            }
            skinningBinding = binding;
            PlaybackPosition.Maximum = clip.Duration;
            PlaybackPosition.IsEnabled = true;
            playbackOffset = offset;
            UpdatePlaybackPosition(playbackOffset);
            // 仅为能完整容纳的片段缓存顶点，避免长动作无限占用内存。
            poseCache = cacheAllFrames ? new PosedMesh[clip.Frames.Length][] : null;
            lastFrame = firstFrame;
            RememberPose(firstFrame, firstPose);
            ApplyPose(firstPose);
            RenderScene();
            RunPlaybackWhenVisible(running);
            UpdatePlaybackStatus(running ? (loop ? "循环播放" : "单次播放") : "已暂停");
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!pending.IsCancellationRequested)
            {
                StopPlayback();
                PlaybackStatus.Text = "无法播放动作 · " + ex.Message;
            }
        }
        finally
        {
            if (playbackBake == pending) playbackBake = null;
            UpdatePlaybackControls();
        }
    }

    private void RunPlaybackWhenVisible(bool running)
    {
        resumePlaybackOnShow = running && !IsVisible;
        if (!running || !IsVisible) return;
        renderClockOrigin = null;
        playbackTime.Restart();
        CompositionTarget.Rendering += PlaybackTick;
    }

    private void UpdatePlaybackVisibility()
    {
        if (IsVisible)
        {
            if (resumePlaybackOnShow && playbackClip != null) RunPlaybackWhenVisible(running: true);
        }
        else if (playbackTime.IsRunning)
        {
            playbackOffset = PlaybackPosition.Value;
            playbackTime.Stop();
            CompositionTarget.Rendering -= PlaybackTick;
            resumePlaybackOnShow = true;
        }
        UpdatePlaybackControls();
    }

    private static async Task<ModelAnimationClip> BakePlaybackAsync(LocalGameSource game, PreviewScene preview,
        GameAnimationMetadata action, GameAnimationSlot slot, string directory, bool loop, CancellationToken token)
    {
        Task<ModelAnimationClip> Bake(GameAnimationSlot phase) => game.BakeModelAnimationAsync(preview.Path, action.Path,
            phase.Index, directory, token, previewVertexCount: preview.Vertices, faceModelPath: preview.SourceModel.FaceModelPath);

        var first = await Bake(slot);
        if (loop || slot.Name != "cbnm_jump_1") return first;
        var frames = first.Frames.ToList();
        foreach (var name in new[] { "cbnm_jump_2", "cbnm_jump_3" })
        {
            if (action.Slots.FirstOrDefault(candidate => candidate.Name == name) is not { } phase) continue;
            var clip = await Bake(phase);
            if (!clip.BoneNames.SequenceEqual(first.BoneNames)) continue;
            frames.AddRange(clip.Frames);
        }
        return first with { Frames = frames.ToArray(), Duration = frames.Count / first.FramesPerSecond };
    }

    private async void PlaybackTick(object? sender, EventArgs e)
    {
        if (!playbackTime.IsRunning || scene is not { } preview || playbackClip is not { } clip) return;
        var seconds = playbackOffset + playbackTime.Elapsed.TotalSeconds;
        if (e is RenderingEventArgs rendering)
        {
            // 使用预计呈现时间，避免 UI 回调排队抖动使相邻采样帧被重复或跳过。
            renderClockOrigin ??= rendering.RenderingTime.TotalSeconds - seconds;
            seconds = Math.Max(0, rendering.RenderingTime.TotalSeconds - renderClockOrigin.Value);
        }
        var finished = !loopPlayback && seconds >= clip.Duration;
        var elapsed = loopPlayback ? seconds % clip.Duration : Math.Min(clip.Duration, seconds);
        if (!PlaybackPosition.IsMouseCaptureWithin) UpdatePlaybackPosition(elapsed, forceTimeLabel: false);
        if (framePending) return;
        var frame = finished ? clip.Frames.Length - 1 : Math.Clamp((int)(elapsed * clip.FramesPerSecond), 0, clip.Frames.Length - 1);
        if (frame == lastFrame)
        {
            if (finished) CompletePlayback(clip.Duration);
            return;
        }
        var generation = playbackGeneration;
        framePending = true;
        try
        {
            var positions = poseCache?[frame] ?? recentPoses.GetValueOrDefault(frame);
            if (positions == null)
            {
                var binding = skinningBinding;
                positions = await Task.Run(() => PreparePose(preview, clip, frame, binding));
            }
            if (generation != playbackGeneration || !playbackTime.IsRunning) return;
            RememberPose(frame, positions);
            ApplyPose(positions);
            lastFrame = frame;
            if (finished) CompletePlayback(clip.Duration);
        }
        catch (Exception ex)
        {
            if (generation == playbackGeneration)
            {
                StopPlayback();
                PlaybackStatus.Text = "蒙皮失败 · " + ex.Message;
            }
        }
        finally
        {
            if (generation == playbackGeneration) framePending = false;
        }
    }

    private void CompletePlayback(double duration)
    {
        playbackTime.Stop();
        CompositionTarget.Rendering -= PlaybackTick;
        UpdatePlaybackPosition(duration);
        UpdatePlaybackStatus("播放完毕");
        UpdatePlaybackControls();
    }

    private static PosedMesh[] PreparePose(PreviewScene preview, ModelAnimationClip clip, int frame, LocalGameSource.ModelSkinningBinding? binding = null)
    {
        binding ??= LocalGameSource.CreateModelSkinningBinding(preview.SourceModel, clip);
        var meshPositions = binding.SkinFrame(frame);
        var result = new PosedMesh[meshPositions.Length];
        for (var mesh = 0; mesh < result.Length; mesh++)
        {
            var vertices = meshPositions[mesh];
            var sources = preview.Meshes[mesh].Sources;
            var points = new Point3D[sources?.Length ?? vertices.Length];
            for (var i = 0; i < points.Length; i++)
            {
                var vertex = sources == null ? vertices[i] : sources[i].Position(vertices);
                points[i] = new Point3D((vertex.X - preview.Center.X) * preview.Scale,
                    (vertex.Y - preview.Center.Y) * preview.Scale, (vertex.Z - preview.Center.Z) * preview.Scale);
            }
            var positions = new Point3DCollection(points);
            positions.Freeze();
            Vector3DCollection? normals = null;
            var sourceMesh = preview.SourceModel.Meshes[mesh];
            if (sourceMesh.Normals.Length == vertices.Length &&
                vertices.Length > 0)
            {
                var skinned = binding.SkinNormals(frame, mesh, sourceMesh.Normals);
                normals = new Vector3DCollection(points.Length);
                for (var i = 0; i < points.Length; i++)
                {
                    var normal = sources == null ? skinned[i] : sources[i].Position(skinned);
                    normals.Add(new Vector3D(normal.X, normal.Y, normal.Z));
                }
                normals.Freeze();
            }
            result[mesh] = new(positions, normals);
        }
        return result;
    }

    private void RememberPose(int frame, PosedMesh[] positions)
    {
        if (poseCache != null)
        {
            poseCache[frame] = positions;
            return;
        }
        if (recentPoses.ContainsKey(frame)) return;
        while (recentPoses.Count >= recentPoseLimit && recentPoseOrder.TryDequeue(out var oldest))
            recentPoses.Remove(oldest);
        recentPoses.Add(frame, positions);
        recentPoseOrder.Enqueue(frame);
    }

    private void UpdatePlaybackStatus(string state)
    {
        if (playbackClip is not { } clip) return;
        var name = (PlaybackSlot.SelectedItem as GameAnimationSlot)?.Name ?? "动作";
        var layer = clip.IsFaceAnimation ? "面部表情" : clip.FaceLayerStatus;
        PlaybackStatus.Text = $"{name} · {clip.Duration:0.00} 秒 · 采样 {clip.FramesPerSecond:0} fps · {state}" +
            (layer == null ? "" : " · " + layer);
        PlaybackStatus.ToolTip = "动作采样率与窗口刷新率分别计算；实际呈现受显示器、WPF 和模型开销影响。";
    }

    private void UpdatePlaybackPosition(double seconds, bool forceTimeLabel = true)
    {
        updatingPosition = true;
        try { PlaybackPosition.Value = seconds; }
        finally { updatingPosition = false; }
        // 滑块跟随渲染时钟，时间文字单独限频，减少文本布局。
        if (!forceTimeLabel && Math.Abs(seconds - lastTimeLabelPosition) < 0.1) return;
        lastTimeLabelPosition = seconds;
        PlaybackPositionText.Text = $"{seconds:0.00} / {playbackClip?.Duration ?? 0:0.00} 秒";
    }

    private void SeekAnimation(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingPosition || playbackClip is not { } clip || scene is not { } preview) return;
        var running = playbackTime.IsRunning;
        playbackOffset = Math.Clamp(e.NewValue, 0, clip.Duration);
        playbackTime.Reset();
        if (running) playbackTime.Start();
        renderClockOrigin = null;
        // 使跳转前尚未完成的后台帧失效；保持原来的播放或暂停状态。
        playbackGeneration++;
        framePending = false;
        var frame = Math.Clamp((int)(playbackOffset * clip.FramesPerSecond), 0, clip.Frames.Length - 1);
        try
        {
            var positions = poseCache?[frame] ?? recentPoses.GetValueOrDefault(frame)
                ?? PreparePose(preview, clip, frame, skinningBinding);
            RememberPose(frame, positions);
            ApplyPose(positions);
            lastFrame = frame;
            UpdatePlaybackPosition(playbackOffset);
        }
        catch (Exception ex)
        {
            StopPlayback();
            PlaybackStatus.Text = "跳转失败 · " + ex.Message;
        }
    }

    private void ApplyPose(PosedMesh[] positions)
    {
        if (animatedGeometry is not { } geometries) return;
        for (var mesh = 0; mesh < geometries.Length; mesh++)
        {
            geometries[mesh].Positions = positions[mesh].Positions;
            if (positions[mesh].Normals is { } normals) geometries[mesh].Normals = normals;
        }
        foreach (var (source, solid) in animatedHairInteriors)
        {
            solid.Positions = source.Positions;
            solid.Normals = source.Normals;
        }
    }

    private async Task LoadDefaultAnimationAsync(PreviewScene preview)
    {
        try
        {
            if (source is not { } game || GodbertAnimationSettings.ReadDirectory() == null) return;
            var playerPose = usePlayerPose;
            var path = await Task.Run(() => game.FindDefaultModelAnimation(preview.Path, playerPose: playerPose));
            if (path != null && ReferenceEquals(scene, preview) && requestedActionPath == null)
                await OpenAnimation(path, frameIdle: true);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(scene, preview)) PlaybackStatus.Text = "无法读取默认动作 · " + ex.Message;
        }
        finally { if (IsVisible && ReferenceEquals(scene, preview)) ActionListExpanded(ActionList, new RoutedEventArgs()); }
    }

    private static long EstimatePoseBytes(PreviewScene preview) => preview.Meshes.Select((mesh, index) =>
        128L + mesh.Geometry.Positions.Count * 24L +
        (preview.SourceModel.Meshes[index].Normals.Length > 0 ? mesh.Geometry.Positions.Count * 24L : 0L)).Sum();

    private void PrepareAnimatedGeometry(PreviewScene preview)
    {
        animatedGeometry = preview.Meshes.Select(mesh => mesh.Geometry.CloneCurrentValue()).ToArray();
        var poseBytes = EstimatePoseBytes(preview);
        recentPoseLimit = (int)Math.Max(1, 64L * 1024 * 1024 / Math.Max(1L, poseBytes));
    }
    private async Task<bool> SwapCharacterSceneAsync(LocalGameSource game, PreviewScene previous, PreviewScene preview, CancellationToken token)
    {
        while (ReferenceEquals(scene, previous))
        {
            token.ThrowIfCancellationRequested();
            if (playbackBake != null)
            {
                await playbackPreparation.WaitAsync(token);
                continue;
            }
            var oldClip = playbackClip;
            if (oldClip == null)
            {
                ShowScene(preview, startIdle: false, frameCamera: false);
                return true;
            }

            var loop = loopPlayback;
            var clip = oldClip;
            if (previous.SourceModel.FaceModelPath != preview.SourceModel.FaceModelPath && loadedAction is { } action &&
                PlaybackSlot.SelectedItem is GameAnimationSlot slot && GodbertAnimationSettings.ReadDirectory() is { } directory)
                clip = await BakePlaybackAsync(game, preview, action, slot, directory, loop, token);
            var seconds = Math.Clamp(PlaybackPosition.Value, 0, clip.Duration);
            var frame = Math.Clamp((int)(seconds * clip.FramesPerSecond), 0, clip.Frames.Length - 1);
            var (binding, pose) = await Task.Run(() =>
            {
                var skinning = LocalGameSource.CreateModelSkinningBinding(preview.SourceModel, clip);
                token.ThrowIfCancellationRequested();
                return (skinning, PreparePose(preview, clip, frame, skinning));
            }, token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(scene, previous)) return false;
            if (!ReferenceEquals(playbackClip, oldClip)) continue;

            var running = playbackTime.IsRunning || resumePlaybackOnShow;
            StopPlayback(restoreScene: false);
            PrepareAnimatedGeometry(preview);
            skinningBinding = binding;
            playbackClip = clip;
            loopPlayback = loop;
            playbackOffset = seconds;
            lastFrame = frame;
            RememberPose(frame, pose);
            ApplyPose(pose);
            ShowScene(preview, startIdle: false, frameCamera: false);
            PlaybackPosition.Maximum = clip.Duration;
            PlaybackPosition.IsEnabled = true;
            UpdatePlaybackPosition(seconds);
            RunPlaybackWhenVisible(running);
            UpdatePlaybackStatus(running ? (loop ? "循环播放" : "单次播放") : "已暂停");
            UpdatePlaybackControls();
            return true;
        }
        return false;
    }
    private void StopAnimation(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        PlaybackStatus.Text = "已停止";
    }

    private void StopPlayback(bool restoreScene = true)
    {
        playbackBake?.Cancel();
        playbackBake = null;
        CompositionTarget.Rendering -= PlaybackTick;
        playbackGeneration++;
        framePending = false;
        poseCache = null;
        skinningBinding = null;
        recentPoses.Clear();
        recentPoseOrder.Clear();
        playbackOffset = 0;
        if (PlaybackPosition != null)
        {
            PlaybackPosition.IsEnabled = false;
            updatingPosition = true;
            try { PlaybackPosition.Value = 0; }
            finally { updatingPosition = false; }
            PlaybackPositionText.Text = "0.00 / 0.00 秒";
        }
        playbackTime.Reset();
        resumePlaybackOnShow = false;
        renderClockOrigin = null;
        playbackClip = null;
        var wasAnimated = animatedGeometry != null;
        animatedGeometry = null;
        if (restoreScene && wasAnimated) RenderScene();
        if (PlaybackStart != null) UpdatePlaybackControls();
    }
}
