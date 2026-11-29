using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Lumina.Excel;

namespace FFXIVPatchParser;

public sealed record BattleNpcModelName(uint RowId, string Name);
public readonly record struct BattleNpcAppearance(string Scale, string Customize, string Equipment, string Parts);

public sealed record NamedModelEntry(string Category, string Name, string SourceSheet, uint SourceRowId,
    uint ModelCharaId, int ModelType, int ModelId, int BodyId, int Variant, string Path, string NameSource,
    uint? NameRowId = null)
{
    public IReadOnlyList<BattleNpcModelName> BattleNames { get; init; } = [];
    public IReadOnlyList<NamedModelEntry> SourceRows { get; init; } = [];
    public BattleNpcAppearance? BattleAppearance { get; init; }
    public string? EventScale { get; init; }
    public string? IconPath { get; init; }
}

public sealed partial class LocalGameSource
{
    private IReadOnlyList<NamedModelEntry>? namedModels;
    private static string MountModelDescription(int type, int model, int body) => (type, model) switch
    {
        (2, 1) => "陆行鸟",
        (2, 2) => "魔导装甲",
        (3, 46) when body == 5 => "兵队水龙蜥",
        (3, 46) => "龙蜥",
        (3, 100) => "斯莱普尼尔（奥丁坐骑）",
        (3, 168) => "马",
        (3, 296) => "鳐鱼",
        (3, 317) => "猎鹰",
        (3, 448) => "烈羽争锋蒸汽炮台",
        (3, 479) => "渡渡鸟",
        (3, 907) => "强力机兵",
        (3, 936) => "宇宙滑板",
        _ => $"坐骑模型 {model:D4}"
    };
    // 已对照国服 7.58 的副本、名称行和模型。上游模块及版本见 knowledge/model-catalog.md。
    private static readonly IReadOnlyDictionary<uint, uint> BossModNameRows = new Dictionary<uint, uint>
    {
        [16661] = 12854,
        [17065] = 12881,
        [16832] = 13029,
        [18371] = 13861,
        [18544] = 14093,
        [18992] = 14284,
        [19195] = 14378,
        [19202] = 14379
    };
    // Verified against the exact CHS 2026.11.03.0000.0000 datamining schema and installed EXH.
    // InfSein/ffxiv-datamining-mixed commit 9e2c05c0ed8205d5397031152f62a34900355de4.
    // Hash covers every physical column's ID, type and offset, not just the fields used below.
    private static readonly IReadOnlyDictionary<string, string> NamedModelSchemas = new Dictionary<string, string>
    {
        ["NotoriousMonster"] = "FDA3CBBB8E46DDADCE9A6BBC26E0AC6C17EA7DF6A91CDCA2CFF64102CED68382",
        ["ModelChara"] = "74DFEB27907B1E47C8A225B99EE7420EB5FD8B72B971F64A7313219D9AC62054",
        ["Companion"] = "60FAE1DFE0670A758C97140C927D22BAB43684CB2D96148FB91A3A6F20C2B7A7",
        ["Mount"] = "30ACD83F1712DCE7C7E29E8E3057D4B582E4C9214C93442F346288F6DD6B9443",
        ["Ornament"] = "34602100C2F018C8A862902176ABE0DEC89AC5909ECE1F0A5BDA03D3E4A97BFE",
        ["Pet"] = "4750E5BC0F2DCDCC78CCD848027D91198D970DA664380DACB959ED1379110C95",
        ["BNpcBase"] = "A83C5C3201F0905C8CE24CF6ABDE8954A19F8E5D7706349784D8B1D6DE1E0919",
        ["BNpcName"] = "B6574AAF82F7B118F5270EFEBBD6A1118B734776CFDC60A8DFA1EBC94CD508C3",
        ["ENpcBase"] = "1648F370E115EF42DEE3905E34E54EF3BA4AFB0EEBE6E123B56204CCE202B999",
        ["ENpcResident"] = "0A1539E3852CD0988F1A7AF9715C71A40E79D953BC9E70DEFDA10FF78DB5CE05"
    };

    /// <summary>Offline EXD joins and index lookups only; never scans DAT headers or downloads data.</summary>
    public Task<IReadOnlyList<NamedModelEntry>> ListNamedModelsAsync(CancellationToken token = default,
        IProgress<string>? progress = null, bool refresh = false) => Task.Run<IReadOnlyList<NamedModelEntry>>(() =>
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (!refresh && namedModels is not null) return namedModels;
            Dictionary<uint, string[]> Read(string sheet, params int[] columns)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report("正在读取本地模型目录 · " + sheet);
                var (header, language) = ReadSheetHeader(sheet);
                var signature = string.Join(";", header.ColumnDefinitions.Select((c, i) => $"{i}:{c.Type}:{c.Offset}"));
                if (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signature))) != NamedModelSchemas[sheet])
                    throw new NotSupportedException($"{sheet} 的本地 EXH 与已验证模型定义不一致；请使用深度扫描或更新定义。");
                var rows = new Dictionary<uint, string[]>();
                foreach (var row in game.Excel.GetSheet<RawRow>(language, sheet))
                {
                    token.ThrowIfCancellationRequested();
                    rows.Add(row.RowId, columns.Select(c => Cell(row.ReadColumn(c)).Display).ToArray());
                }
                return rows;
            }
            static int Number(string value) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : 0;
            var models = Read("ModelChara", 0, 1, 2, 3);
            var companion = Read("Companion", 0, 8);
            var mounts = Read("Mount", 0, 8, 30);
            var ornaments = Read("Ornament", 8, 0);
            var pets = Read("Pet", 0);
            var battle = Read("BNpcBase", 5, 4, 6, 7, 13);
            var battleNames = Read("BNpcName", 0);
            var events = Read("ENpcBase", 35, 34);
            var eventNames = Read("ENpcResident", 0);
            var hints = NpcNameHints.ReadCached();
            var result = new List<NamedModelEntry>();
            var referenced = new HashSet<uint>();
            var paths = new Dictionary<uint, string[]>();
            string[] Paths(uint modelRow, int type, int model, int body)
            {
                if (paths.TryGetValue(modelRow, out var cached)) return cached;
                IEnumerable<string> candidates = type switch
                {
                    3 => [$"chara/monster/m{model:D4}/obj/body/b{body:D4}/model/m{model:D4}b{body:D4}.mdl"],
                    2 => EquipmentSlots.Select(slot => $"chara/demihuman/d{model:D4}/obj/equipment/e{body:D4}/model/d{model:D4}e{body:D4}_{slot}.mdl"),
                    4 => [$"chara/weapon/w{model:D4}/obj/body/b{body:D4}/model/w{model:D4}b{body:D4}.mdl"],
                    _ => [] // Human NPCs need appearance/equipment assembly, not a fabricated single MDL.
                };
                return paths[modelRow] = candidates.Where(game.FileExists).ToArray();
            }
            void Add(string category, string name, string sourceSheet, uint sourceId, uint modelRow, string nameSource,
                uint? nameRowId = null, IReadOnlyList<BattleNpcModelName>? sourceNames = null,
                BattleNpcAppearance? appearance = null, string? eventScale = null, string? iconPath = null)
            {
                token.ThrowIfCancellationRequested();
                if (modelRow == 0 || !models.TryGetValue(modelRow, out var row)) return;
                var type = Number(row[0]); var model = Number(row[1]); var body = Number(row[2]); var variant = Number(row[3]);
                foreach (var path in Paths(modelRow, type, model, body).Take(1))
                {
                    result.Add(new(category, string.IsNullOrWhiteSpace(name) ? $"{sourceSheet} #{sourceId}" : name,
                        sourceSheet, sourceId, modelRow, type, model, body, variant, path, nameSource, nameRowId)
                        { BattleNames = sourceNames ?? [], BattleAppearance = appearance, EventScale = eventScale, IconPath = iconPath });
                    referenced.Add(modelRow);
                }
            }
            var namedMounts = mounts.Where(pair => !string.IsNullOrWhiteSpace(pair.Value[0]))
                .ToLookup(pair => pair.Value[1], StringComparer.Ordinal);
            foreach (var (category, sheet, rows) in new[] { ("宠物", "Companion", companion), ("坐骑", "Mount", mounts), ("时尚配饰", "Ornament", ornaments) })
                foreach (var (id, cells) in rows)
                {
                    var icon = sheet == "Mount" ? Number(cells[2]) : 0;
                    var modelRow = (uint)Number(cells[1]);
                    var name = cells[0];
                    var source = sheet + ".Singular (本地CHS)";
                    if (sheet == "Mount" && string.IsNullOrWhiteSpace(name) && models.TryGetValue(modelRow, out var model))
                    {
                        var sameModel = namedMounts[cells[1]].ToArray();
                        var names = sameModel.Select(pair => pair.Value[0]).Distinct().ToArray();
                        if (names.Length == 1)
                        {
                            name = names[0];
                            source = $"同一 ModelChara #{modelRow} 的 Mount #{sameModel[0].Key} · 外观参考名";
                        }
                        else
                        {
                            name = MountModelDescription(Number(model[0]), Number(model[1]), Number(model[2]));
                            source = $"ModelChara #{modelRow} · 模型类别描述";
                        }
                    }
                    Add(category, name, sheet, id, modelRow, source,
                        iconPath: icon > 0 ? RelationResolver.IconPath((uint)icon) : null);
                }

            // TexTools Companions.GetUncachedPetList verifies these model/body identities.
            // Pet itself has NO ModelChara foreign key. Only verified identities are named here.
            // Keep material variants separate rather than assigning a color by guesswork.
            foreach (var (id, row) in models)
            {
                if (Number(row[0]) != 3) continue;
                uint petId = (Number(row[1]), Number(row[2])) switch
                {
                    (7001, 1) => 6, (7001, 2) => 7, (7002, 1) => 23,
                    (7003, 1) => 27, (7004, 1) => 28, (7005, 1) => 29,
                    (7101, 1) => 8, (7101, 2) => 9, (7102, 1) => 10, (7105, 1) => 15, _ => 0
                };
                if (petId != 0 && pets.TryGetValue(petId, out var pet) && pet[0].Length > 0)
                    Add("召唤兽", pet[0], "Pet", petId, id, "TexTools 已验证模型身份 → Pet.Name (本地CHS)");
            }
            var sourceEvidence = new Dictionary<uint, HashSet<uint>>();
            var hunts = new Dictionary<uint, HashSet<uint>>();
            void Record(uint baseId, uint nameId)
            {
                if (nameId == 0 || !battle.ContainsKey(baseId) ||
                    !battleNames.TryGetValue(nameId, out var named) || string.IsNullOrWhiteSpace(named[0])) return;
                if (!sourceEvidence.TryGetValue(baseId, out var sourceIds)) sourceEvidence[baseId] = sourceIds = [];
                sourceIds.Add(nameId);
            }
            Dictionary<uint, string[]> huntRows = [];
            if (SheetNames.Contains("NotoriousMonster"))
            {
                try { huntRows = Read("NotoriousMonster", 0, 2); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
                {
                    progress?.Report($"已跳过狩猎目标名称表：{ex.Message}");
                }
            }
            foreach (var cells in huntRows.Values)
            {
                var baseId = (uint)Number(cells[0]);
                var nameId = (uint)Number(cells[1]);
                if (baseId == 0 || nameId == 0 || !battleNames.TryGetValue(nameId, out var named) ||
                    string.IsNullOrWhiteSpace(named[0])) continue;
                if (!hunts.TryGetValue(baseId, out var ids)) hunts[baseId] = ids = [];
                ids.Add(nameId);
                Record(baseId, nameId);
            }
            foreach (var (id, nameId) in BossModNameRows) Record(id, nameId);
            foreach (var (id, row) in battle)
            {
                var name = ""; var provenance = "无可靠名字映射"; uint? nameRowId = null;
                if (hints.TryGetValue($"B:{id:D7}", out var hint))
                {
                    if (hint.StartsWith("N:", StringComparison.Ordinal) && uint.TryParse(hint.AsSpan(2), out var nameId) && battleNames.TryGetValue(nameId, out var named))
                    { Record(id, nameId); name = named[0]; nameRowId = nameId; provenance = $"Anamnesis BNpcBase→BNpcName #{nameId} (本地CHS)"; }
                    else if (hint.StartsWith("E:", StringComparison.Ordinal) && uint.TryParse(hint.AsSpan(2), out var eventId) && eventNames.TryGetValue(eventId, out var eventName))
                    { name = eventName[0]; nameRowId = eventId; provenance = $"Anamnesis BNpcBase→ENpcResident #{eventId} (本地CHS)"; }
                    else if (!hint.Contains(':')) { name = hint; provenance = "Anamnesis 手工名字"; }
                }
                if (string.IsNullOrWhiteSpace(name) && BossModNameRows.TryGetValue(id, out var bossNameId) &&
                    battleNames.TryGetValue(bossNameId, out var bossName) && !string.IsNullOrWhiteSpace(bossName[0]))
                {
                    name = bossName[0];
                    nameRowId = bossNameId;
                    provenance = $"BossMod 主目标 → BNpcName #{bossNameId}（本地简中）";
                }
                if (string.IsNullOrWhiteSpace(name) && hunts.TryGetValue(id, out var huntIds) && huntIds.Count == 1)
                {
                    var huntId = huntIds.Single();
                    name = battleNames[huntId][0];
                    nameRowId = huntId;
                    provenance = $"NotoriousMonster → BNpcName #{huntId}（本地简中）";
                }
                var sourceNames = sourceEvidence.GetValueOrDefault(id)?.Order()
                    .Select(nameId => new BattleNpcModelName(nameId, battleNames[nameId][0])).ToArray();
                Add("战斗NPC", name, "BNpcBase", id, (uint)Number(row[0]), provenance, nameRowId, sourceNames,
                    new BattleNpcAppearance(row[1], row[2], row[3], row[4]));
            }
            foreach (var (id, row) in events)
            {
                var name = eventNames.GetValueOrDefault(id)?[0];
                Add("事件NPC", name ?? "", "ENpcBase", id, (uint)Number(row[0]), "ENpcResident 同行ID (本地CHS)",
                    string.IsNullOrWhiteSpace(name) ? null : id, eventScale: row[1]);
            }
            foreach (var (id, row) in models)
                if (!referenced.Contains(id)) Add("其他模型", "", "ModelChara", id, id, "仅模型编号");
            namedModels = result.OrderBy(e => e.Category, StringComparer.Ordinal).ThenBy(e => e.Name, StringComparer.CurrentCulture)
                .ThenBy(e => e.ModelCharaId).ThenBy(e => e.Path, StringComparer.Ordinal).ToArray();
            return namedModels;
        }
    }, token);
}
