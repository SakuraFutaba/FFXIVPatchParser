using System.Buffers.Binary;

namespace FFXIVPatchParser;

public sealed partial class LocalGameSource
{
    private readonly Dictionary<string, IReadOnlyList<(string Path, int Slot)>> creatureIdles = new(StringComparer.Ordinal);

    private static bool IsCreatureOwner(string owner) =>
        owner.StartsWith("chara/demihuman/", StringComparison.Ordinal) || owner.StartsWith("chara/monster/", StringComparison.Ordinal);

    // 国服已知的亚人武器动作组。每个候选仍需通过 SqPack 和 PAP 槽表核验。
    private static readonly string[] CreatureIdleGroups =
    [
        "normal", "bt_emp_emp", "bt_swd_sld", "bt_2ax_emp", "bt_2bk_emp", "bt_2bw_emp",
        "bt_2gn_emp", "bt_2km_emp", "bt_2kt_emp", "bt_2rp_emp", "bt_2sp_emp", "bt_2sp_sld",
        "bt_2st_emp", "bt_2sw_emp", "bt_bld_bld", "bt_clw_clw", "bt_dgr_dgr", "bt_stf_emp",
        "bt_stf_sld", "bt_swd_emp", "bt_swd_swd"
    ];

    public IReadOnlyList<(string Path, int Slot)> FindDefaultModelAnimationCandidates(
        string modelPath, CancellationToken token = default, bool playerPose = false)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (AnimationOwner(modelPath) is not { } owner) return [];
            if (!IsCreatureOwner(owner))
            {
                if (FindDefaultModelAnimation(modelPath, token, playerPose) is not { } path) return [];
                var slots = ReadAnimationMetadata(path, token).Slots;
                var idle = slots.FirstOrDefault(s => s.Name == "cbnm_id0") ?? (playerPose ? slots.FirstOrDefault() : null);
                return idle == null ? [] : [(path, idle.Index)];
            }
            if (creatureIdles.TryGetValue(owner, out var cached)) return cached;
            var result = new List<(string Path, int Slot)>();
            var pending = new Queue<string>();
            var visited = new HashSet<string>(StringComparer.Ordinal) { owner };
            pending.Enqueue(owner);
            while (pending.TryDequeue(out var source))
            {
                var category = source.Split('/')[1];
                var names = new[] { "idle", category, "mount", "ornament", "extra" };
                void ReadGroup(int bank, string group)
                {
                    foreach (var name in names)
                    {
                        token.ThrowIfCancellationRequested();
                        var path = $"{source}/animation/a{bank:D4}/{group}/resident/{name}.pap";
                        if (!game.FileExists(path)) continue;
                        try
                        {
                            var slots = ReadAnimationMetadata(path, token).Slots;
                            foreach (var idle in slots.Where(s => s.Name is "cbnm_id0" or "cbbm_id0" or "cblm_id0").OrderByDescending(s => s.Name == "cbnm_id0"))
                                result.Add((path, idle.Index));
                        }
                        catch (InvalidDataException) { }
                    }
                }
                ReadGroup(1, "bt_common");
                if (category == "demihuman")
                    foreach (var group in CreatureIdleGroups) ReadGroup(1, group);
                // 保留同一属主其他已知动作库，以便首选槽为空或只有静止姿势时继续尝试。
                for (var bank = 2; bank <= 200; bank++) ReadGroup(bank, "bt_common");
                if (result.Count == 0)
                {
                    var flyIdle = $"{source}/animation/a0001/bt_common/event_base/event_base_fly_idle.pap";
                    if (game.FileExists(flyIdle))
                        foreach (var slot in ReadAnimationMetadata(flyIdle, token).Slots.Where(s => s.Name == "cbfm_base_fly_idle"))
                            result.Add((flyIdle, slot.Index));
                }
                foreach (var parent in ReadSkeletonParents(source))
                    if (visited.Add(parent)) pending.Enqueue(parent);
            }
            return creatureIdles[owner] = result.AsReadOnly();
        }
    }

    private IEnumerable<string> ReadSkeletonParents(string owner)
    {
        var id = owner.Split('/')[2];
        var data = game.GetFile($"{owner}/skeleton/base/b0001/skl_{id}b0001.sklb")?.Data;
        if (data == null || data.Length < 32 || !data.AsSpan(0, 4).SequenceEqual("blks"u8)) yield break;
        // SKLB 1200 固定四个父骨架，1300 通过表头长度确定父骨架数组的末端。
        int start, end;
        switch (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6)))
        {
            case 0x3133:
                start = 24;
                end = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
                if (end > data.Length || end > BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12))) yield break;
                break;
            case 0x3132:
                start = 16;
                end = 32;
                break;
            default: yield break;
        }
        for (var i = start; i + 4 <= end; i += 4)
        {
            var parent = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i));
            var type = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i + 2));
            if (parent is 0 or > 9999) continue;
            if (type == 2) yield return $"chara/demihuman/d{parent:D4}";
            if (type == 1) yield return $"chara/monster/m{parent:D4}";
            if (type == 0) yield return $"chara/human/c{parent:D4}";
        }
    }
}
