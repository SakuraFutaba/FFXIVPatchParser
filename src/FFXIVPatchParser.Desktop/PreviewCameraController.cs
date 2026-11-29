using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace FFXIVPatchParser.Desktop;

internal sealed class PreviewCameraController
{
    internal readonly record struct ViewState(Point3D Position, double Yaw, double Pitch, Point3D? Pivot = null,
        Point3D? Rider = null, double RiderYaw = 0, bool FollowRider = false,
        double RiderAltitude = 0, double JumpVelocity = 0, bool Flying = false, double FieldOfView = 0);

    private const double RiderTargetHeight = 1.65;
    private const double RiderTurnSpeed = Math.PI * 5;
    // 接近垂直时仍保留少量余角，避免视线与相机向上轴平行。
    private const double MaxPitch = Math.PI / 2 - 0.001;

    private readonly FrameworkElement surface;
    private readonly Viewport3D viewport;
    private readonly PerspectiveCamera camera;
    private readonly double initialYaw, initialPitch;
    private readonly bool modelProjection;
    private readonly MapMouseLook? mouseLook;
    private readonly HashSet<Key> navigationKeys = [];
    private Rect3D sceneBounds = Rect3D.Empty;
    private Rect3D frameBounds = Rect3D.Empty;
    private Point3D cameraPosition;
    private Point3D orbitCenter;
    private bool frameCharacterOrigin;
    private Point? dragOrigin, middleClickOrigin;
    private double yaw, pitch, navigationScale;
    private double? targetDistance;
    private double zoomDistance;
    private bool leftHeld, rightHeld, middleHeld, cameraMoved;
    private bool renderingInput;
    private TimeSpan? lastInputFrame;
    private Point3D? rider;
    private double riderYaw, riderRenderYaw;
    private double riderDistance = 20;
    private bool followRider, riderMoving;
    private (double Yaw, double Pitch)? autoRunHeading;
    private bool riderSceneLoading, pendingAutoRun;

    private double riderAltitude, jumpVelocity;
    private bool riderMounted;
    public bool RiderMounted
    {
        get => riderMounted;
        set
        {
            riderMounted = value;
            if (value || !RiderFlying) return;
            RiderFlying = false;
            UpdateInputSubscription();
        }
    }
    public bool RiderFlying { get; private set; }
    public bool RiderAirborne => riderAltitude > 0 || jumpVelocity > 0;

    public event Action<Point3D, double, bool>? RiderPoseChanged;
    public event Action<Point3D>? PositionChanged;
    public Func<Point3D, Point3D>? GroundRider { get; set; }

    private Vector3D Facing => ViewDirection(yaw, pitch);
    private Vector3D CameraRight => new(Math.Cos(yaw), 0, -Math.Sin(yaw));
    private Vector3D CameraUp => Vector3D.CrossProduct(CameraRight, Facing);

    private static Vector3D ViewDirection(double yaw, double pitch) =>
        new(-Math.Sin(yaw) * Math.Cos(pitch), -Math.Sin(pitch), -Math.Cos(yaw) * Math.Cos(pitch));

    public PreviewCameraController(FrameworkElement surface, Viewport3D viewport, PerspectiveCamera camera,
        double initialYaw, double initialPitch, bool modelProjection = false)
    {
        this.surface = surface;
        this.viewport = viewport;
        this.camera = camera;
        this.modelProjection = modelProjection;
        this.initialYaw = yaw = initialYaw;
        this.initialPitch = pitch = initialPitch;
        if (!modelProjection)
        {
            mouseLook = new MapMouseLook(surface, ApplyMouseDrag, StopInput);
            surface.Unloaded += (_, _) => StopInput();
        }
        InputMethod.SetIsInputMethodEnabled(surface, false);
        surface.MouseDown += StartDrag;
        surface.MouseUp += EndDrag;
        surface.MouseMove += Drag;
        surface.LostMouseCapture += CancelDrag;
        surface.MouseWheel += Zoom;
        surface.PreviewKeyDown += PressNavigationKey;
        surface.PreviewKeyUp += ReleaseNavigationKey;
        surface.LostKeyboardFocus += LoseNavigationFocus;
        surface.IsVisibleChanged += (_, _) => { if (!surface.IsVisible) StopInput(); };
        viewport.SizeChanged += ResizeScene;
    }

    public void SetBounds(Rect3D bounds, Rect3D preferredBounds, bool characterOrigin = false)
    {
        var first = sceneBounds.IsEmpty;
        sceneBounds = bounds;
        frameCharacterOrigin = characterOrigin;
        frameBounds = preferredBounds.IsEmpty ? bounds : preferredBounds;
        if (bounds.IsEmpty)
        {
            riderSceneLoading = false;
            StopInput();
            rider = null;
            riderAltitude = jumpVelocity = 0;
            RiderFlying = false;
            followRider = false;
            UpdateInputSubscription();
        }
        else if (!cameraMoved || first) FrameScene(first);
        else UpdateCamera();
    }

    public void Reset()
    {
        StopInput();
        followRider = false;
        UpdateInputSubscription();
        FrameScene(resetAngle: true);
    }

    public void ResetAtDistance(double distance)
    {
        if (sceneBounds.IsEmpty) return;
        StopInput();
        if (rider.HasValue)
        {
            followRider = true;
            riderDistance = distance;
            yaw = riderYaw - Math.PI;
            pitch = 0.18;
            PlaceRiderCamera();
            cameraMoved = true;
            UpdateCamera();
            return;
        }
        cameraPosition = orbitCenter - Facing * distance;
        cameraMoved = true;
        UpdateCamera();
    }

    public Point3D Position => cameraPosition;

    public ViewState CaptureView() => new(cameraPosition, yaw, pitch, orbitCenter, rider, riderYaw, followRider, riderAltitude,
        jumpVelocity, RiderFlying, camera.FieldOfView);

    public void RestoreView(ViewState view)
    {
        ResetInput(preserveLoadingClick: riderSceneLoading);
        cameraPosition = view.Position;
        if (view.FieldOfView is > 0 and < 180) camera.FieldOfView = view.FieldOfView;
        yaw = view.Yaw;
        pitch = view.Pitch;
        orbitCenter = view.Pivot ?? cameraPosition + Facing * 20;
        rider = view.Rider;
        riderAltitude = view.RiderAltitude;
        jumpVelocity = view.JumpVelocity;
        RiderFlying = view.Flying && RiderMounted;
        riderYaw = riderRenderYaw = view.RiderYaw;
        followRider = view.FollowRider && rider.HasValue;
        UpdateInputSubscription();
        if (followRider)
        {
            riderDistance = (cameraPosition - orbitCenter).Length;
            PlaceRiderCamera();
        }
        NotifyRiderPose(false);
        cameraMoved = true;
        UpdateCamera();
    }

    public void FollowRiderAt(Point3D position)
    {
        if (sceneBounds.IsEmpty) return;
        ResetInput(preserveLoadingClick: riderSceneLoading);
        StartRider(GroundRider?.Invoke(position) ?? position, initialYaw, 0.18);
    }

    public void RecheckRiderGround(Point3D initial, Point3D anchor)
    {
        if (rider != initial || riderMoving || RiderAirborne || RiderFlying ||
            GroundRider?.Invoke(anchor) is not { } grounded || grounded == initial) return;
        rider = grounded;
        NotifyRiderPose(false);
        if (!followRider) return;
        PlaceRiderCamera();
        UpdateCamera();
    }

    private void StartRider(Point3D position, double angle, double elevation)
    {
        rider = position;
        riderAltitude = jumpVelocity = 0;
        RiderFlying = false;
        yaw = angle;
        pitch = elevation;
        riderYaw = riderRenderYaw = yaw + Math.PI;
        riderDistance = 20;
        followRider = true;
        UpdateInputSubscription();
        PlaceRiderCamera();
        NotifyRiderPose(false);
        cameraMoved = true;
        UpdateCamera();
    }

    private void PlaceRiderCamera()
    {
        if (rider is not { } position) return;
        orbitCenter = position + new Vector3D(0, RiderTargetHeight, 0);
        cameraPosition = orbitCenter - Facing * riderDistance;
    }

    private void NotifyRiderPose(bool moving)
    {
        riderMoving = moving;
        if (rider is { } position) RiderPoseChanged?.Invoke(position, riderRenderYaw, moving);
    }

    public void GoTo(Point3D position, Point3D riderPosition)
    {
        if (sceneBounds.IsEmpty) return;
        RestoreView(new(position, initialYaw, 0.08, Rider: riderPosition, RiderYaw: initialYaw + Math.PI));
    }

    public void MoveToCoordinates(Point3D position)
    {
        if (sceneBounds.IsEmpty) return;
        StopInput();
        var offset = position - cameraPosition;
        Translate(offset);
        cameraPosition = position;
        rider += offset;
        NotifyRiderPose(false);
        cameraMoved = true;
        UpdateCamera();
    }

    private void FrameScene(bool resetAngle)
    {
        if (sceneBounds.IsEmpty) return;
        if (resetAngle)
        {
            yaw = initialYaw;
            pitch = initialPitch;
            cameraMoved = false;
        }
        FrameBounds(frameBounds, 0.36, frameCharacterOrigin);
    }

    public void FocusBounds(Rect3D bounds)
    {
        if (sceneBounds.IsEmpty || bounds.IsEmpty) return;
        StopInput();
        followRider = false;
        UpdateInputSubscription();
        cameraMoved = true;
        FrameBounds(bounds, 0.5);
    }

    private void FrameBounds(Rect3D bounds, double depthMargin, bool characterOrigin = false)
    {
        var size = new Vector3D(bounds.SizeX, bounds.SizeY, bounds.SizeZ);
        var center = bounds.Location + size / 2;
        orbitCenter = characterOrigin ? new Point3D(0, center.Y, 0) : center;
        var aspect = viewport.ActualWidth > 0 && viewport.ActualHeight > 0 ? viewport.ActualWidth / viewport.ActualHeight : 1;
        var horizontal = Math.Tan(camera.FieldOfView * Math.PI / 360);
        double distance;
        if (modelProjection)
        {
            // WPF 使用水平视场角。每个角点的深度不同，需要分别满足视锥的宽高限制。
            var facing = Facing;
            var right = CameraRight;
            var up = CameraUp;
            var frustum = horizontal * 0.92;
            distance = 0.02;
            for (var corner = 0; corner < 8; corner++)
            {
                var offset = (center - orbitCenter) + new Vector3D((corner & 1) == 0 ? -size.X : size.X,
                    (corner & 2) == 0 ? -size.Y : size.Y, (corner & 4) == 0 ? -size.Z : size.Z) / 2;
                var projected = Math.Max(Math.Abs(Vector3D.DotProduct(offset, right)),
                    Math.Abs(Vector3D.DotProduct(offset, up)) * aspect);
                distance = Math.Max(distance, projected / frustum - Vector3D.DotProduct(offset, facing));
            }
        }
        else
        {
            distance = Math.Max(Project(size, CameraRight), Project(size, CameraUp) * aspect) / (2 * horizontal)
                + Project(size, Facing) * depthMargin;
            distance = Math.Max(2, distance);
        }
        cameraPosition = orbitCenter - Facing * distance;
        navigationScale = Math.Max(0.1, size.Length);
        UpdateCamera();
    }

    private void ResizeScene(object sender, SizeChangedEventArgs e)
    {
        if (!cameraMoved) FrameScene(resetAngle: false);
        else UpdateCamera();
    }

    private double sceneryDistance;
    public void SetSceneryDistance(double value)
    {
        if (sceneryDistance == value) return;
        sceneryDistance = value;
        UpdateCamera();
    }

    private void UpdateCamera()
    {
        if (sceneBounds.IsEmpty) return;
        var facing = Facing;
        var size = new Vector3D(sceneBounds.SizeX, sceneBounds.SizeY, sceneBounds.SizeZ);
        var centerDepth = Vector3D.DotProduct(sceneBounds.Location + size / 2 - cameraPosition, facing);
        var padding = Math.Clamp(navigationScale * 0.015, 0.025, 1);
        var radius = Project(size, facing) / 2 + padding;
        var positionChanged = camera.Position != cameraPosition;
        camera.Position = cameraPosition;
        camera.LookDirection = facing;
        if (modelProjection)
        {
            // 模型包围盒取自绑定姿势。动作可以越过它，投影需要留出前后余量。
            camera.FarPlaneDistance = Math.Max(Math.Max(1, sceneryDistance), centerDepth + radius + navigationScale * 2);
            camera.NearPlaneDistance = Math.Clamp(camera.FarPlaneDistance * 0.00002, 0.0002, 0.01);
        }
        else
        {
            camera.NearPlaneDistance = sceneryDistance > 0
                ? padding * 0.1 : Math.Max(padding * 0.1, centerDepth - radius);
            camera.FarPlaneDistance = Math.Max(sceneryDistance, Math.Max(camera.NearPlaneDistance + padding, centerDepth + radius));
        }
        if (positionChanged) PositionChanged?.Invoke(cameraPosition);
    }

    private static double Project(Vector3D size, Vector3D axis)
        => size.X * Math.Abs(axis.X) + size.Y * Math.Abs(axis.Y) + size.Z * Math.Abs(axis.Z);

    public void BeginRiderSceneLoad() => riderSceneLoading = true;

    public void FinishRiderSceneLoad()
    {
        riderSceneLoading = false;
        if (!pendingAutoRun) return;
        pendingAutoRun = false;
        ToggleAutoRun();
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        if ((sceneBounds.IsEmpty && !riderSceneLoading) ||
            e.ChangedButton is not (MouseButton.Left or MouseButton.Right or MouseButton.Middle)) return;
        surface.Focus();
        if (!surface.IsMouseCaptured && !surface.CaptureMouse()) return;
        mouseLook?.FlushMotion();
        dragOrigin = e.GetPosition(surface);
        UpdateMouseButtons(e);
        if (e.StylusDevice == null && e.ChangedButton is (MouseButton.Left or MouseButton.Right))
            BeginMouseLook();
        if (!modelProjection && (riderSceneLoading || rider.HasValue) &&
            e.ChangedButton == MouseButton.Middle && !leftHeld && !rightHeld)
            middleClickOrigin = dragOrigin;
        e.Handled = true;
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (dragOrigin is not { } previous) return;
        if (mouseLook?.IsActive == true)
        {
            e.Handled = true;
            return;
        }
        var current = e.GetPosition(surface);
        UpdateMiddleClick(current);
        var delta = current - previous;
        dragOrigin = current;
        ApplyMouseDrag(delta);
    }

    private void BeginMouseLook()
    {
        if (!sceneBounds.IsEmpty && (leftHeld || rightHeld)) mouseLook?.Start();
    }

    private void ApplyMouseDrag(Vector delta)
    {
        if (sceneBounds.IsEmpty || delta.LengthSquared <= 0) return;
        if (middleHeld && !followRider && mouseLook?.IsActive != true)
        {
            var scale = DetailSpeed() / Math.Max(1, viewport.ActualWidth) * 3;
            var offset = (-delta.X * CameraRight + delta.Y * CameraUp) * scale;
            if (modelProjection) cameraPosition += offset;
            else Translate(offset);
        }
        else if (leftHeld || rightHeld)
        {
            Rotate(-delta.X * 0.005, delta.Y * 0.005, modelProjection || leftHeld && !rightHeld);
            if (followRider && rightHeld)
            {
                if (autoRunHeading.HasValue) autoRunHeading = (yaw, pitch);
                riderYaw = yaw + Math.PI;
                UpdateInputSubscription();
            }
        }
        else return;
        cameraMoved = true;
        UpdateCamera();
    }

    private void Rotate(double yawDelta, double pitchDelta, bool orbit)
    {
        if (followRider)
        {
            yaw += yawDelta;
            pitch = Math.Clamp(pitch + pitchDelta, -MaxPitch, MaxPitch);
            PlaceRiderCamera();
            return;
        }
        var previousPitch = pitch;
        yaw += yawDelta;
        pitch = Math.Clamp(pitch + pitchDelta, -MaxPitch, MaxPitch);
        if (!orbit) return;

        var rotation = Matrix3D.Identity;
        rotation.Rotate(new Quaternion(new Vector3D(0, 1, 0), yawDelta * 180 / Math.PI));
        rotation.Rotate(new Quaternion(CameraRight, (previousPitch - pitch) * 180 / Math.PI));
        cameraPosition = orbitCenter + rotation.Transform(cameraPosition - orbitCenter);
    }

    private void Translate(Vector3D offset)
    {
        cameraPosition += offset;
        orbitCenter += offset;
    }

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (!surface.IsMouseCaptured) return;
        mouseLook?.FlushMotion();
        UpdateMouseButtons(e);
        if (!leftHeld && !rightHeld && mouseLook?.IsActive == true)
        {
            mouseLook.Stop();
            dragOrigin = e.GetPosition(surface);
        }
        if (e.ChangedButton == MouseButton.Middle)
        {
            UpdateMiddleClick(e.GetPosition(surface));
            if (middleClickOrigin.HasValue) ToggleAutoRun();
            middleClickOrigin = null;
        }
        if (!leftHeld && !rightHeld && !middleHeld) surface.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void UpdateMouseButtons(MouseEventArgs e) => SetMouseButtons(e.LeftButton == MouseButtonState.Pressed,
        e.RightButton == MouseButtonState.Pressed, e.MiddleButton == MouseButtonState.Pressed);

    private void SetMouseButtons(bool left, bool right, bool middle)
    {
        leftHeld = left;
        rightHeld = right;
        middleHeld = middle;
        if (leftHeld || rightHeld) middleClickOrigin = null;
        if (leftHeld && rightHeld) CancelAutoRun();
        UpdateInputSubscription();
    }

    private void UpdateMiddleClick(Point current)
    {
        if (middleClickOrigin is { } start &&
            (Math.Abs(current.X - start.X) >= SystemParameters.MinimumHorizontalDragDistance ||
             Math.Abs(current.Y - start.Y) >= SystemParameters.MinimumVerticalDragDistance))
            middleClickOrigin = null;
    }

    private void ToggleAutoRun()
    {
        if (modelProjection || Held(Key.W) != 0 || Held(Key.S) != 0) return;
        if (riderSceneLoading)
        {
            // 单击可以早于首批场景实例。等人物视角的起点准备好，再开始移动。
            pendingAutoRun = !pendingAutoRun;
            return;
        }
        if (sceneBounds.IsEmpty || !rider.HasValue) return;
        if (!followRider)
        {
            followRider = true;
            PlaceRiderCamera();
            cameraMoved = true;
            UpdateCamera();
        }
        autoRunHeading = autoRunHeading.HasValue ? null : (yaw, pitch);
        UpdateInputSubscription();
    }

    private void CancelAutoRun()
    {
        autoRunHeading = null;
        pendingAutoRun = false;
    }

    private void CancelDrag(object sender, MouseEventArgs e)
    {
        mouseLook?.Stop();
        dragOrigin = middleClickOrigin = null;
        leftHeld = rightHeld = middleHeld = false;
        UpdateInputSubscription();
    }

    private void StopInput() => ResetInput(preserveLoadingClick: false);

    private void ResetInput(bool preserveLoadingClick)
    {
        mouseLook?.Stop();
        navigationKeys.Clear();
        targetDistance = null;
        autoRunHeading = null;
        leftHeld = rightHeld = false;
        if (!preserveLoadingClick)
        {
            pendingAutoRun = false;
            middleClickOrigin = null;
        }
        if (!middleClickOrigin.HasValue)
        {
            dragOrigin = null;
            middleHeld = false;
            if (surface.IsMouseCaptured) surface.ReleaseMouseCapture();
        }
        if (riderMoving) NotifyRiderPose(false);
        UpdateInputSubscription();
    }

    private void LoseNavigationFocus(object sender, KeyboardFocusChangedEventArgs e) => StopInput();

    private void Zoom(object sender, MouseWheelEventArgs e)
    {
        if (sceneBounds.IsEmpty || e.Delta == 0) return;
        NudgeZoom(e.Delta / 120.0);
        e.Handled = true;
    }

    private void NudgeZoom(double notches)
    {
        if (!targetDistance.HasValue) zoomDistance = (cameraPosition - orbitCenter).Length;
        var distance = targetDistance ?? zoomDistance;
        var minimum = followRider ? 2.5 : Math.Clamp(navigationScale * 0.0002, 0.005, 0.25);
        var maximum = followRider ? 80 : Math.Max(distance, Math.Max(100, navigationScale * 12));
        targetDistance = Math.Clamp(distance * Math.Exp(-0.12 * notches * SpeedMultiplier()), minimum, maximum);
        cameraMoved = true;
        UpdateInputSubscription();
    }

    private bool StepZoom(double deltaTime)
    {
        if (targetDistance is not { } target) return false;
        var distance = zoomDistance;
        var next = target + (distance - target) * Math.Exp(-12 * deltaTime);
        if (Math.Abs(next - target) < Math.Max(0.00005, target * 0.0005))
        {
            next = target;
            targetDistance = null;
            UpdateInputSubscription();
        }
        // 原地转向后旋转中心可以偏离视轴；滚轮沿当前朝向推进，保留独立的环绕中心。
        if (followRider)
        {
            riderDistance = next;
            PlaceRiderCamera();
        }
        else cameraPosition += Facing * (distance - next);
        zoomDistance = next;
        return true;
    }

    private void PressNavigationKey(object sender, KeyEventArgs e)
    {
        var key = NavigationKey(e);
        if (key == Key.Escape && mouseLook?.IsActive == true)
        {
            StopInput();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) ||
            !IsMovementKey(key) && !IsSpeedKey(key)) return;
        if (key is Key.W or Key.S) CancelAutoRun();
        if (sceneBounds.IsEmpty) return;
        if (navigationKeys.Add(key) && !e.IsRepeat && key == Key.Space && followRider && !RiderAirborne)
        {
            RiderFlying = RiderMounted;
            jumpVelocity = RiderFlying ? 0 : 7;
            if (RiderFlying) riderAltitude = 0.25;
            if (RiderFlying && rider is { } start)
            {
                rider = start + new Vector3D(0, riderAltitude, 0);
                PlaceRiderCamera();
                UpdateCamera();
            }
            NotifyRiderPose(riderMoving);
        }
        UpdateInputSubscription();
        e.Handled = true;
    }

    private void ReleaseNavigationKey(object sender, KeyEventArgs e)
    {
        if (!navigationKeys.Remove(NavigationKey(e))) return;
        UpdateInputSubscription();
        e.Handled = true;
    }

    private void UpdateInputSubscription()
    {
        var needsInput = followRider && (autoRunHeading.HasValue || RiderAirborne && !RiderFlying || riderYaw != riderRenderYaw) ||
            targetDistance.HasValue || (!modelProjection && leftHeld && rightHeld) || navigationKeys.Any(IsMovementKey);
        if (!needsInput && riderMoving) NotifyRiderPose(false);
        if (renderingInput == needsInput) return;
        renderingInput = needsInput;
        lastInputFrame = null;
        if (needsInput) CompositionTarget.Rendering += AdvanceCamera;
        else CompositionTarget.Rendering -= AdvanceCamera;
    }

    private static Key NavigationKey(KeyEventArgs e) => e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;

    private bool IsMovementKey(Key key) => key is Key.A or Key.D or Key.Left or Key.Right or Key.Up or Key.Down ||
        !modelProjection && key is (Key.W or Key.S or Key.Space or Key.Q);

    private static bool IsSpeedKey(Key key) => key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl;

    private void AdvanceCamera(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs frame) return;
        var deltaTime = lastInputFrame is { } previous
            ? Math.Clamp((frame.RenderingTime - previous).TotalSeconds, 0, 0.05) : 0;
        lastInputFrame = frame.RenderingTime;
        if (deltaTime <= 0) return;
        StepCamera(deltaTime);
        if (StepZoom(deltaTime)) UpdateCamera();
    }

    private void StepCamera(double deltaTime)
    {
        if (followRider)
        {
            StepRiderInput(deltaTime);
            return;
        }
        if (modelProjection)
        {
            var yawDelta = (Held(Key.A, Key.Left) - Held(Key.D, Key.Right)) * 1.65 * deltaTime;
            var pitchDelta = (Held(Key.Down) - Held(Key.Up)) * 1.45 * deltaTime;
            if (yawDelta == 0 && pitchDelta == 0) return;
            Rotate(yawDelta, pitchDelta, orbit: true);
            cameraMoved = true;
            UpdateCamera();
            return;
        }

        int Axis(Key plus, Key minus) => (navigationKeys.Contains(plus) ? 1 : 0) - (navigationKeys.Contains(minus) ? 1 : 0);
        var horizontal = Axis(Key.D, Key.A);
        var strafe = leftHeld || rightHeld;
        var turn = Axis(Key.Right, Key.Left) + (strafe ? 0 : horizontal);
        var tilt = Axis(Key.Down, Key.Up);
        Rotate(-turn * 1.65 * deltaTime, tilt * 1.45 * deltaTime, orbit: false);
        var advancing = navigationKeys.Contains(Key.W) || (leftHeld && rightHeld);
        var forward = (advancing ? 1 : 0) - (navigationKeys.Contains(Key.S) ? 1 : 0);
        var velocity = Facing * forward + CameraRight * (strafe ? horizontal : 0) + new Vector3D(0, Axis(Key.Space, Key.Q), 0);
        if (velocity.LengthSquared > 1) velocity.Normalize();
        if (velocity.LengthSquared == 0 && turn == 0 && tilt == 0) return;
        Translate(velocity * (DetailSpeed() * SpeedMultiplier() * deltaTime));
        cameraMoved = true;
        UpdateCamera();
    }

    private int Held(Key key, Key alternate = Key.None) =>
        navigationKeys.Contains(key) || navigationKeys.Contains(alternate) ? 1 : 0;

    private bool StepRiderYaw(double deltaTime)
    {
        if (riderRenderYaw == riderYaw) return false;
        // 保留相机和移动的即时响应，仅让人物沿最短角度转到新的朝向。
        var angle = Math.IEEERemainder(riderYaw - riderRenderYaw, Math.Tau);
        var step = RiderTurnSpeed * deltaTime;
        riderRenderYaw = Math.Abs(angle) <= step ? riderYaw : riderRenderYaw + Math.CopySign(step, angle);
        return true;
    }

    private void StepRiderInput(double deltaTime)
    {
        if (rider is not { } position) return;
        var heightKeys = navigationKeys.Contains(Key.LeftCtrl) || navigationKeys.Contains(Key.RightCtrl) ||
            Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var horizontalInput = Held(Key.D) - Held(Key.A);
        var strafing = leftHeld || rightHeld;
        var steer = strafing ? 0 : -horizontalInput * 1.65 * deltaTime;
        var turn = steer + (Held(Key.Left) - Held(Key.Right)) * 1.65 * deltaTime;
        var tilt = heightKeys ? 0 : Held(Key.Down) - Held(Key.Up);
        Rotate(turn, tilt * 1.45 * deltaTime, orbit: true);
        if (autoRunHeading is { } travel && steer != 0) autoRunHeading = (travel.Yaw + steer, travel.Pitch);
        var height = heightKeys ? Held(Key.Up) - Held(Key.Down) : 0;
        if (height != 0)
        {
            var horizontal = riderDistance * Math.Cos(pitch);
            pitch = Math.Clamp(Math.Atan2(riderDistance * Math.Sin(pitch) + height * 4 * deltaTime, horizontal),
                -MaxPitch, MaxPitch);
            riderDistance = horizontal / Math.Cos(pitch);
        }
        var advancing = autoRunHeading.HasValue || leftHeld && rightHeld;
        var forward = Math.Max(Held(Key.W), advancing ? 1 : 0) - Held(Key.S);
        if (RiderFlying && !RiderMounted) RiderFlying = false;
        var heading = autoRunHeading ?? (Yaw: yaw, Pitch: pitch);
        var direction = ViewDirection(heading.Yaw, RiderFlying ? heading.Pitch : 0) * forward
            + CameraRight * (strafing ? horizontalInput : 0);
        var moving = direction.LengthSquared > 0;
        var speed = 7.5 * SpeedMultiplier();
        var distance = speed * deltaTime;
        var ground = position - new Vector3D(0, riderAltitude, 0);
        if (moving)
        {
            direction.Normalize();
            // 保留镜头俯仰带来的高度变化，地面查询只沿水平投影推进。
            var horizontalDirection = new Vector3D(direction.X, 0, direction.Z);
            // 高速爬坡时分段采样，避免一步超过地面查询的垂直范围。
            var steps = (int)Math.Ceiling(distance);
            var stride = distance / steps;
            for (var step = 0; step < steps; step++)
            {
                var next = ground + horizontalDirection * stride;
                var sampled = GroundRider?.Invoke(next) ?? next;
                var surfaceDistance = (sampled - ground).Length;
                if (!RiderAirborne && surfaceDistance > stride * 1.001)
                {
                    var adjusted = ground + (sampled - ground) * (stride / surfaceDistance);
                    sampled = GroundRider?.Invoke(adjusted) ?? adjusted;
                }
                ground = sampled;
            }
            riderYaw = Math.Atan2(direction.X, direction.Z);
        }
        else if (steer != 0) riderYaw += steer;
        var airborne = RiderAirborne;
        if (RiderFlying)
        {
            var vertical = direction.Y + Held(Key.Space) - Held(Key.Q);
            riderAltitude = Math.Max(0, position.Y - ground.Y + vertical * distance);
            RiderFlying = riderAltitude > 0;
        }
        else if (airborne)
        {
            jumpVelocity -= 18 * deltaTime;
            riderAltitude = Math.Max(0, position.Y - ground.Y + jumpVelocity * deltaTime);
            if (riderAltitude == 0) jumpVelocity = 0;
        }
        rider = ground + new Vector3D(0, riderAltitude, 0);
        var rotated = StepRiderYaw(deltaTime);
        if (moving || riderMoving || airborne || rotated) NotifyRiderPose(moving);
        if (rotated || airborne && !RiderAirborne) UpdateInputSubscription();
        if (!airborne && !moving && turn == 0 && tilt == 0 && height == 0) return;
        PlaceRiderCamera();
        cameraMoved = true;
        UpdateCamera();
    }

    private double SpeedMultiplier()
    {
        var modifiers = Keyboard.Modifiers;
        var shift = navigationKeys.Contains(Key.LeftShift) || navigationKeys.Contains(Key.RightShift) || modifiers.HasFlag(ModifierKeys.Shift);
        var ctrl = navigationKeys.Contains(Key.LeftCtrl) || navigationKeys.Contains(Key.RightCtrl) || modifiers.HasFlag(ModifierKeys.Control);
        return shift == ctrl ? 1 : shift ? 10.0 : 0.1;
    }

    private double DetailSpeed()
    {
        var orbit = frameBounds;
        var nearest = new Point3D(Math.Clamp(cameraPosition.X, orbit.X, orbit.X + orbit.SizeX),
            Math.Clamp(cameraPosition.Y, orbit.Y, orbit.Y + orbit.SizeY),
            Math.Clamp(cameraPosition.Z, orbit.Z, orbit.Z + orbit.SizeZ));
        var minimum = Math.Clamp(navigationScale * 0.04, 0.2, 7);
        return Math.Clamp(minimum + (cameraPosition - nearest).Length * 0.22, minimum, Math.Max(minimum * 2, navigationScale * 0.42));
    }
}
