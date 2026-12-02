using System.Buffers.Binary;
using System.Numerics;

namespace FFXIVPatchParser;

public sealed record GameCreatorOption(int Value, string Label, uint IconId = 0, GameCharacterPartOption? Part = null);
public sealed record GameCreatorMenu(int LabelId, int CustomizeField, int Default, IReadOnlyList<GameCreatorOption> Options)
{
    public string? LocalizedLabel { get; init; }
}
public sealed record GameCreatorOptions(
    IReadOnlyList<GameCreatorMenu> Menus, IReadOnlyList<IReadOnlyList<GameCreatorOption>> FaceFeatures,
    float HeightMin, float HeightMax, float AppendageMin, float AppendageMax, Vector3 BustMin, Vector3 BustMax)
{
    public float Height(int value) => float.Lerp(HeightMin, HeightMax, Math.Clamp(value, 0, 100) / 100f);
    public float Appendage(int value) => float.Lerp(AppendageMin, AppendageMax, Math.Clamp(value, 0, 100) / 100f);
    public Vector3 Bust(int value) => Vector3.Lerp(BustMin, BustMax, Math.Clamp(value, 0, 100) / 100f);
}

public readonly record struct GameCharacterBoneShape(Vector3 Bust, float Tail, float Ears);

public sealed partial class LocalGameSource
{
    private readonly Dictionary<(string Code, uint Tribe), GameCreatorOptions> creatorOptions = new();

    public GameCreatorOptions? ReadCharacterCreatorOptions(string code, uint tribe, CancellationToken token = default)
    {
        if (!TryDescribeHumanBody(code, out var race, out var gender, out _) || tribe is < 1 or > 16 || (tribe + 1) / 2 != race)
            return null;
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (creatorOptions.TryGetValue((code, tribe), out var cached)) return cached;
            var rows = ReadVerifiedAnimationSheet("CharaMakeType", "50cdbeef", token);
            var row = rows.FirstOrDefault(row => (int)row.ReadColumn(0) == race && (int)row.ReadColumn(1) == tribe
                && (sbyte)row.ReadColumn(2) == gender);
            if (row.Equals(default(Lumina.Excel.RawRow))) return null;
            humanColors ??= game.GetFile("chara/xls/charamake/human.cmp")?.Data ?? [];
            if (humanColors.Length != 0x2D980) return null;
            var menu = new List<GameCreatorMenu>();
            var cosmetics = ReadVerifiedAnimationSheet("CharaMakeCustomize", "c30e9b73", token).ToDictionary(row => row.RowId);
            var labels = GetVerifiedRawSheet("Lobby", "54075f2e");
            int Value(int column) => Convert.ToInt32(row.ReadColumn(column));
            for (var i = 0; i < 28; i++)
            {
                var label = Value(3 + i);
                if (label == 0) continue;
                var count = Math.Min(Value(87 + i), 100);
                var field = Value(171 + i);
                var options = new List<GameCreatorOption>();
                if (field is 14 or 15 or 16 or 17 or 18 or 19 or 22 or 24)
                {
                    for (var n = 0; n < count; n++)
                    {
                        var parameter = (uint)Value(199 + i + n * 28);
                        if (field == 24)
                        {
                            if (!cosmetics.TryGetValue(parameter, out var cosmetic)) continue;
                            var id = (byte)cosmetic.ReadColumn(0);
                            if (id == 0 || game.FileExists($"chara/common/texture/decal_face/_decal_{id}.tex"))
                                options.Add(new(id, id == 0 ? "无面妆" : $"面妆 {n}", (uint)cosmetic.ReadColumn(1)));
                        }
                        else if (field == 22 && race is not (2 or 3))
                        {
                            var ear = race == 8;
                            var id = n + 1;
                            var name = $"{(ear ? 'z' : 't')}{id:D4}";
                            var slot = ear ? "zer" : "til";
                            var path = $"chara/human/{code}/obj/{(ear ? "zear" : "tail")}/{name}/model/{code}{name}_{slot}.mdl";
                            if (game.FileExists(path)) options.Add(new(id, $"类型 {id}", parameter, new(slot, path, $"类型 {id}") { IconId = parameter }));
                        }
                        else options.Add(new(n + 1, field == 15 ? (n == 0 ? "较大" : "较小") : $"类型 {n + 1}",
                            parameter >= 100000 ? parameter : 0));
                    }
                }
                var text = labels?.GetRowOrDefault((uint)label);
                menu.Add(new(label, field, Value(31 + i), options)
                {
                    LocalizedLabel = text.HasValue ? ReadAnimationText(text.Value, 3) : null
                });
            }
            var faceFeatures = Enumerable.Range(0, 8).Select(face => (IReadOnlyList<GameCreatorOption>)Enumerable.Range(0, 7)
                .Select(bit => new GameCreatorOption(1 << bit, $"特征 {bit + 1}", (uint)Value(3459 + bit * 8 + face)))
                .Where(feature => feature.IconId != 0).ToArray()).ToArray();
            var start = humanColors.Length - 80 * 56 + (int)((race - 1) * 10 + (tribe - 1) % 2) * 56;
            float Float(int i) => BinaryPrimitives.ReadSingleLittleEndian(humanColors.AsSpan(start + i * sizeof(float), sizeof(float)));
            var offset = 4 * gender;
            return creatorOptions[(code, tribe)] = new(menu, faceFeatures, Float(offset), Float(offset + 1),
                Float(offset + 2), Float(offset + 3), new(Float(8), Float(9), Float(10)), new(Float(11), Float(12), Float(13)));
        }
    }

    public GameTexture? ReadCreatorIcon(uint id) => ReadGameIcon(id, highQuality: false);

    public GameTexture? ReadHighQualityIcon(uint id) => ReadGameIcon(id, highQuality: true);

    private GameTexture? ReadGameIcon(uint id, bool highQuality)
    {
        lock (gate)
        {
            var folder = highQuality ? "hq/" : "";
            var path = $"ui/icon/{id / 1000 * 1000:D6}/{folder}{id:D6}";
            if (game.FileExists(path + "_hr1.tex")) return ReadTexture(path + "_hr1.tex");
            return game.FileExists(path + ".tex") ? ReadTexture(path + ".tex") : null;
        }
    }
}
