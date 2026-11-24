namespace FFXIVPatchParser;

public sealed partial class LocalGameSource
{
    public (GameTerritoryGeometry Geometry, AvfxPreview[] Effects) ReadLobbyStage(int number, CancellationToken token)
    {
        if (number is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(number));
        var zone = $"z1c{number}";
        var layout = ReadTerritoryLayout($"bg/ffxiv/zon_z1/chr/{zone}/level/{zone}.lvb", token);
        var geometry = LoadTerritoryGeometry(layout, new() { MaxTriangles = 900000, PreviewLod = 1 }, token: token);
        return (geometry, number == 1 ? ReadLobbyEffects(layout.BasePath, token) : []);
    }

    public AvfxPreview[] ReadLobbyEffects(string basePath, CancellationToken token)
    {
        Lumina.Data.Files.LgbFile? file;
        lock (gate) file = game.GetFile<Lumina.Data.Files.LgbFile>(basePath + "level/vfx.lgb");
        if (file == null) return [];
        var effects = new List<AvfxPreview>();
        foreach (var instance in file.Layers.SelectMany(layer => layer.InstanceObjects))
        {
            token.ThrowIfCancellationRequested();
            if (instance.Object is not Lumina.Data.Parsing.Layer.LayerCommon.VFXInstanceObject { IsAutoPlay: 1 } effect) continue;
            var preview = ReadAvfxPreview(effect.AssetPath, null, token, sceneModels: true);
            var transform = TerritoryTransform(instance.Transform);
            effects.Add(preview with { Tracks = preview.Tracks.Select(track => track with { Anchor = track.Anchor * transform }).ToArray() });
        }
        return effects.ToArray();
    }
}
