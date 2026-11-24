using System.IO;
using System.Windows;
using System.Windows.Media.Media3D;

namespace FFXIVPatchParser.Desktop;

public partial class MapPreview
{
    private const double DefaultMapFieldOfView = 55;
    private GameTitleCamera? titleCamera;
    private double? titleCameraStartedAt;
    private GameTitleCameraPose? lastTitlePose;

    private static GameTitleCamera? ReadSceneTitleCamera(LocalGameSource game, NamedMapEntry entry, CancellationToken token)
    {
        if (entry.Bg != "ex5/05_zon_z6/chr/z6c1/level/z6c1") return null;
        const string path = "cut/ex5/titlog/titlog07000/titlog07000.cutb";
        try
        {
            return game.ReadTitleCameras(path, token)
                .FirstOrDefault(camera => camera.LinkedToTimeline && camera.DurationFrames > 0);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    private void ClearTitleCamera()
    {
        titleCamera = null;
        titleCameraStartedAt = null;
        lastTitlePose = null;
        MapCamera.FieldOfView = DefaultMapFieldOfView;
        MapCamera.UpDirection = new Vector3D(0, 1, 0);
        ReplayTitleCameraButton.Visibility = Visibility.Collapsed;
    }

    private void ReplayTitleCamera(object sender, RoutedEventArgs e) => StartTitleCamera();

    private void StartTitleCamera()
    {
        titleCameraStartedAt = lobbyClock.Elapsed.TotalSeconds;
        lastTitlePose = null;
        UpdateTitleCamera(titleCameraStartedAt.Value);
    }

    private void InterruptTitleCamera(object sender, RoutedEventArgs e) => titleCameraStartedAt = null;

    private void UpdateTitleCamera(double elapsed)
    {
        if (titleCamera is not { } clip || titleCameraStartedAt is not { } started) return;
        var frame = (float)((elapsed - started) * 30) - clip.StartFrame;
        if (frame < 0) return;
        var pose = clip.Sample(Math.Min(frame, clip.DurationFrames - 1));
        if (lastTitlePose == null || pose.Position != lastTitlePose.Position ||
            pose.Direction != lastTitlePose.Direction || pose.Up != lastTitlePose.Up)
        {
            var p = pose.Position;
            var d = pose.Direction;
            var position = new Point3D(p.X, p.Y, p.Z);
            var forward = new Vector3D(d.X, d.Y, d.Z);
            var yaw = Math.Atan2(-d.X, -d.Z);
            var pitch = -Math.Asin(Math.Clamp(d.Y, -1, 1));
            camera.RestoreView(new(position, yaw, pitch, position + forward * 20));
            MapCamera.UpDirection = new Vector3D(pose.Up.X, pose.Up.Y, pose.Up.Z);
        }
        if (pose.VerticalFovDegrees is > 0 and < 179 && MapViewport.ActualHeight > 0 && MapViewport.ActualWidth > 0)
        {
            // 原投影输入为垂直视场角，WPF 的 PerspectiveCamera 采用水平视场角。
            var aspect = MapViewport.ActualWidth / MapViewport.ActualHeight;
            MapCamera.FieldOfView = Math.Atan(Math.Tan(pose.VerticalFovDegrees.Value * Math.PI / 360) * aspect) * 360 / Math.PI;
        }
        lastTitlePose = pose;
        if (frame >= clip.DurationFrames - 1) titleCameraStartedAt = null;
    }
}
