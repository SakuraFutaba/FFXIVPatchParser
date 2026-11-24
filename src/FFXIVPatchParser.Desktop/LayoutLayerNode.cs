namespace FFXIVPatchParser.Desktop;

public sealed record LayoutLayerNode(string Name, LayoutGroupNode[] Groups)
{
    internal static LayoutLayerNode[] Build(GameTerritoryLayout layout) =>
        layout.Instances.GroupBy(instance => instance.Layer)
            .Select(layer => new LayoutLayerNode(layer.Key, layer.GroupBy(instance => instance.SharedGroupChain)
                .Select(group => new LayoutGroupNode(group.Key.Length == 0 ? "直属实例" : $"共享组 {group.Key.TrimStart('/')}",
                    group.Select(instance => new LayoutInstanceNode(instance)).ToArray())).ToArray())).ToArray();
}

public sealed record LayoutGroupNode(string Name, LayoutInstanceNode[] Instances);
public sealed record LayoutInstanceNode(GameTerritoryInstance Instance)
{
    public string Name => $"{Instance.InstanceId?.ToString() ?? "地形"} · {Instance.ModelPath}";
    public string Detail => $"世界变换 {Instance.Transform}";
}

public sealed record LayoutEventNode(System.Numerics.Vector3 Position, string Label)
{
    internal static LayoutEventNode FromEvent(GameLayoutEvent evt) => new(evt.Transform.Translation,
        $"EventObject · {evt.Layer}{evt.GroupChain} · 实例 {evt.InstanceId} → 绑定 {evt.BoundInstanceId} · 世界位置 {evt.Transform.Translation}");

    internal static LayoutEventNode FromMarker(GameLayoutMarker marker) => new(marker.Transform.Translation,
        $"{marker.Kind} · {marker.Layer}{marker.GroupChain} · 实例 {marker.InstanceId} · 世界位置 {marker.Transform.Translation} {marker.Fields}");
}
