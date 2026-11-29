using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Media3D;

namespace FFXIVPatchParser.Desktop;

public partial class MapPreview
{
    private StartPosition? startPosition;
    private readonly Dictionary<(uint TerritoryId, string ScenePath), string> coordinateDrafts = [];
    private bool updatingCoordinateText;
    private Point3D? sceneEntrance;
    private (Point3D Anchor, Point3D Position)? provisionalRiderStart;
    private static string StartPositionsPath => Path.Combine(Workspace.Temp, "ui", "map-start-positions.json");

    private void ShowStartPosition(uint territoryId)
    {
        StartPositionControls.Visibility = territoryId != 0 ? Visibility.Visible : Visibility.Collapsed;
        startPosition = null;
        StartPositionStatus.Text = "";
        if (territoryId != 0)
        {
            try
            {
                if (ReadStartPositions().TryGetValue(territoryId, out var saved) && saved != null && IsValidPosition(saved.Position))
                    startPosition = saved;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                StartPositionStatus.Text = "无法读取预览起点：" + ex.Message;
            }
        }
        RefreshStartPositionControls();
    }

    private void SaveCurrentView(object sender, RoutedEventArgs e)
    {
        if (!SaveCurrentViewButton.IsEnabled) return;
        var view = camera.CaptureView();
        var point = view.Position;
        var rider = RiderVisible.IsChecked == true || view.FollowRider ? view.Rider : null;
        UpdateStartPosition(new(point.X, point.Y, point.Z, view.Yaw, view.Pitch, WritePivot(view.Pivot),
            WritePivot(rider), rider.HasValue ? view.RiderYaw : null, view.FollowRider));
    }

    private void RefreshStartPositionControls()
    {
        (uint TerritoryId, string ScenePath)? key = selectedMap is { } map ? CameraMapKey(map) : null;
        var draft = key is { } mapKey ? coordinateDrafts.GetValueOrDefault(mapKey) : null;
        var ready = key.HasValue && displayedCameraMap == key && !sceneBounds.IsEmpty &&
            StartPositionControls.Visibility == Visibility.Visible;
        StartPositionInput.IsEnabled = SaveCurrentViewButton.IsEnabled = ready;
        ClearStartPositionButton.IsEnabled = startPosition != null;
        JumpCoordinatesButton.IsEnabled = ready && draft != null;
        SetCoordinateText(draft ?? (ready ? FormatPosition(camera.Position) : ""));
    }

    private void ShowCameraPosition(Point3D position)
    {
        if (StartPositionInput.IsEnabled && displayedCameraMap is { } key && !coordinateDrafts.ContainsKey(key))
            SetCoordinateText(FormatPosition(position));
    }

    private void SetCoordinateText(string text)
    {
        if (StartPositionInput.Text == text) return;
        updatingCoordinateText = true;
        try { StartPositionInput.Text = text; }
        finally { updatingCoordinateText = false; }
    }

    private void CoordinateTextChanged(object sender, TextChangedEventArgs e)
    {
        if (updatingCoordinateText || StartPositionInput?.IsEnabled != true || displayedCameraMap is not { } key) return;
        coordinateDrafts[key] = StartPositionInput.Text;
        JumpCoordinatesButton.IsEnabled = true;
        StartPositionStatus.Text = "";
    }

    private void CoordinateInputKeyDown(object sender, KeyEventArgs e)
    {
        if (!JumpCoordinatesButton.IsEnabled) return;
        if (e.Key == Key.Enter) GoToCoordinates(sender, e);
        else if (e.Key == Key.Escape)
        {
            ResetCoordinateDraft();
            StartPositionStatus.Text = "";
        }
        else return;
        e.Handled = true;
    }

    private void ResetCoordinateDraft()
    {
        if (displayedCameraMap is { } key) coordinateDrafts.Remove(key);
        RefreshStartPositionControls();
    }

    private void GoToCoordinates(object sender, RoutedEventArgs e)
    {
        if (!JumpCoordinatesButton.IsEnabled) return;
        if (!TryParsePosition(StartPositionInput.Text, out var point))
        {
            StartPositionStatus.Text = "请输入三个有效数字，例如 100, 5, 100。";
            return;
        }
        groundSample = null;
        provisionalRiderStart = null;
        camera.MoveToCoordinates(point);
        ResetCoordinateDraft();
        StartPositionStatus.Text = "";
        MapSurface.Focus();
    }

    private void ClearStartPosition(object sender, RoutedEventArgs e) => UpdateStartPosition(null);

    private void GoToStart(object sender, RoutedEventArgs e)
    {
        if (!ApplyStartPosition()) return;
        ResetCoordinateDraft();
        MapSurface.Focus();
    }

    private bool ApplyStartPosition()
    {
        if (sceneBounds.IsEmpty || (startPosition == null && sceneEntrance == null)) return false;
        groundSample = null;
        provisionalRiderStart = null;
        if (startPosition is not { } saved)
        {
            camera.FollowRiderAt(DefaultRiderPosition());
            return true;
        }

        var pivot = ReadPivot(saved.Pivot);
        var rider = ReadPivot(saved.Rider);
        if (rider == null)
        {
            // 旧起点只保存镜头。用保存的取景中心推导落点，纯坐标记录则取所填坐标。
            var anchor = pivot ?? saved.Position;
            rider = GroundRiderPosition(anchor);
            if (!previewComplete) provisionalRiderStart = (anchor, rider.Value);
        }

        if (saved is { Yaw: { } yaw, Pitch: { } pitch } && double.IsFinite(yaw) && double.IsFinite(pitch))
            camera.RestoreView(new(saved.Position, yaw, pitch, pivot, rider, saved.RiderYaw ?? yaw + Math.PI,
                saved.FollowRider == true && pivot.HasValue));
        else camera.GoTo(saved.Position, rider.Value);
        return true;
    }

    private void SettleSavedRiderStart()
    {
        if (provisionalRiderStart is not { } start) return;
        provisionalRiderStart = null;
        camera.RecheckRiderGround(start.Position, start.Anchor);
    }

    private void SetSceneEntrance(Point3D? coordinate)
    {
        sceneEntrance = coordinate;
        SceneEntranceHint.Text = coordinate is { } entrance ? "出生圈  " + FormatPosition(entrance) : "";
        SceneEntranceHint.Visibility = coordinate != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateStartButton();
    }

    private void UpdateStartButton() => GoToStartButton.Visibility = !sceneBounds.IsEmpty && (startPosition != null || sceneEntrance != null)
        ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateStartPosition(StartPosition? preset)
    {
        if (selectedMap is not { } map) return;
        try
        {
            var entries = ReadStartPositions();
            if (preset != null) entries[map.TerritoryId] = preset;
            else entries.Remove(map.TerritoryId);
            WriteStartPositions(entries);
            startPosition = preset;
            StartPositionStatus.Text = preset != null ? "已保存此区域的预览起点"
                : sceneEntrance != null ? "已恢复出生圈起点" : "已恢复自动视角";
            if (preset == null)
            {
                FrameInitialRider();
                ResetCoordinateDraft();
            }
            else RefreshStartPositionControls();
            UpdateStartButton();
            if (MapSurface.IsVisible && !sceneBounds.IsEmpty) MapSurface.Focus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            StartPositionStatus.Text = "无法保存预览起点：" + ex.Message;
        }
    }

    private static Dictionary<uint, StartPosition> ReadStartPositions()
    {
        var path = StartPositionsPath;
        return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<uint, StartPosition>>(File.ReadAllText(path), Workspace.Json) ?? [] : [];
    }

    private static void WriteStartPositions(Dictionary<uint, StartPosition> entries)
    {
        var path = StartPositionsPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(entries, Workspace.Json));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static Point3D? ReadPivot(JsonElement? pivot)
    {
        if (pivot is not { ValueKind: JsonValueKind.Object } value || !TryReadCoordinate(value, "x", out var x) ||
            !TryReadCoordinate(value, "y", out var y) || !TryReadCoordinate(value, "z", out var z)) return null;
        var point = new Point3D(x, y, z);
        return IsValidPosition(point) ? point : null;
    }

    private static bool TryReadCoordinate(JsonElement point, string axis, out double coordinate)
    {
        coordinate = default;
        return point.TryGetProperty(axis, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out coordinate);
    }

    private static JsonElement? WritePivot(Point3D? pivot) =>
        pivot is { } point && IsValidPosition(point) ? JsonSerializer.SerializeToElement(point, Workspace.Json) : null;

    private static bool TryParsePosition(string text, out Point3D point)
    {
        point = default;
        var values = text.Trim().Trim('(', ')').Split([',', '，', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (values.Length != 3 || !double.TryParse(values[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
            !double.TryParse(values[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
            !double.TryParse(values[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z)) return false;
        point = new Point3D(x, y, z);
        return IsValidPosition(point);
    }

    private static bool IsValidPosition(Point3D point) =>
        Math.Abs(point.X) <= 1_000_000 && Math.Abs(point.Y) <= 1_000_000 && Math.Abs(point.Z) <= 1_000_000;

    private static string FormatPosition(Point3D point) => FormattableString.Invariant($"{point.X:0.###}, {point.Y:0.###}, {point.Z:0.###}");

    private sealed record StartPosition(double X, double Y, double Z,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Yaw = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Pitch = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Pivot = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Rider = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? RiderYaw = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? FollowRider = null)
    {
        [JsonIgnore]
        public Point3D Position => new(X, Y, Z);
    }
}
