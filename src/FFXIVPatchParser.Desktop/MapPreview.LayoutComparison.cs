using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace FFXIVPatchParser.Desktop;

public partial class MapPreview
{
    private CancellationTokenSource? layoutComparison;

    private async void CompareLayout(object sender, RoutedEventArgs args)
    {
        if (LayoutTree.DataContext is not LayoutLayerNode[] layers || selectedMap is not { } entry) return;
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = "选择旧版安装目录、game 或 sqpack" };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        layoutComparison?.Cancel();
        using var request = new CancellationTokenSource();
        layoutComparison = request;
        LayoutDifferenceVisual.Content = null;
        LayoutDifferenceText.Text = "正在读取旧版布局…";
        try
        {
            var result = await Task.Run(() =>
            {
                using var previous = new LocalGameSource(picker.FolderName);
                var old = previous.ReadTerritoryLayout(entry.ScenePath, request.Token);
                var current = layers.SelectMany(layer => layer.Groups).SelectMany(group => group.Instances).Select(node => node.Instance);
                return CompareInstances(old, current, request.Token);
            }, request.Token);
            request.Token.ThrowIfCancellationRequested();
            LayoutDifferenceVisual.Content = result.Markers;
            LayoutDifferenceText.Text = result.Summary;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!request.IsCancellationRequested) LayoutDifferenceText.Text = ex.Message; }
        finally { if (layoutComparison == request) layoutComparison = null; }
    }

    private static (Model3DGroup Markers, string Summary) CompareInstances(GameTerritoryLayout old,
        IEnumerable<GameTerritoryInstance> current, CancellationToken token)
    {
        if (old.Instances.Count == 0) throw new InvalidOperationException("旧版没有可读取的布局实例，无法比较。");
        static object Key(GameTerritoryInstance item) =>
            (item.Layer, item.SharedGroupChain, item.InstanceId, item.IsTerrain ? item.ModelPath : "");
        var before = old.Instances.ToLookup(Key);
        var after = current.ToLookup(Key);
        var meshes = new[] { new MeshGeometry3D(), new MeshGeometry3D(), new MeshGeometry3D() };
        var counts = new int[3];
        int ambiguous = 0;
        foreach (var key in before.Select(group => group.Key).Union(after.Select(group => group.Key)))
        {
            token.ThrowIfCancellationRequested();
            var a = before[key].ToArray();
            var b = after[key].ToArray();
            if (a.Length > 1 || b.Length > 1) { ambiguous++; continue; }
            if (a.Length == 1 && b.Length == 1 && a[0].Transform == b[0].Transform && a[0].ModelPath == b[0].ModelPath) continue;
            int kind = a.Length == 0 ? 0 : b.Length == 0 ? 1 : 2;
            counts[kind]++;
            var p = (b.FirstOrDefault() ?? a[0]).Transform.Translation;
            var mesh = meshes[kind];
            int first = mesh.Positions.Count;
            mesh.Positions.Add(new(p.X - 0.6, p.Y, p.Z - 0.4));
            mesh.Positions.Add(new(p.X + 0.6, p.Y, p.Z - 0.4));
            mesh.Positions.Add(new(p.X, p.Y + 1.5, p.Z));
            mesh.Positions.Add(new(p.X, p.Y, p.Z + 0.6));
            foreach (int index in new[] { 0,1,2, 1,3,2, 3,0,2, 0,3,1 }) mesh.TriangleIndices.Add(first + index);
        }
        var markers = new Model3DGroup();
        var colors = new[] { Colors.LimeGreen, Colors.Crimson, Colors.Gold };
        for (int i = 0; i < meshes.Length; i++)
        {
            var material = new EmissiveMaterial(new SolidColorBrush(colors[i]));
            markers.Children.Add(new GeometryModel3D(meshes[i], material) { BackMaterial = material });
        }
        markers.Freeze();
        return (markers, $"绿：新增 {counts[0]}　红：移除 {counts[1]}　黄：变换或模型路径变化 {counts[2]}。同键多实例 {ambiguous} 组未配对。\n" + string.Join("\n", old.Warnings.Take(3)));
    }
}
