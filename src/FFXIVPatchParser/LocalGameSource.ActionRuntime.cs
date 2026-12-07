namespace FFXIVPatchParser;

public sealed record GameActionBarAction(uint Id, string Name, uint IconId, double CastSeconds, double RecastSeconds,
    byte CooldownGroup, byte AdditionalCooldownGroup, double AdditionalRecastSeconds, byte MaxCharges,
    uint ComboActionId, bool PreservesCombo, uint ProcStatusId)
{
    // EXH 使用一基组号，客户端计时器数组的通用复唱组索引是 57。
    public const byte GlobalCooldownGroup = 58;

    public bool SharesCooldownWith(GameActionBarAction other) => Id == other.Id ||
        UsesCooldownGroup(other.CooldownGroup) ||
        other.AdditionalRecastSeconds > 0 && UsesCooldownGroup(other.AdditionalCooldownGroup);

    public bool UsesCooldownGroup(byte group) => group != 0 &&
        (CooldownGroup == group || AdditionalCooldownGroup == group && AdditionalRecastSeconds > 0);
}

public sealed partial class LocalGameSource
{
    public GameActionBarAction? ReadActionBarAction(uint actionId, byte level = 100)
    {
        if (actionId == 0) return null;
        lock (gate)
        {
            var actions = GetVerifiedRawSheet("Action", "c5217018");
            if (actions == null || !actions.TryGetRow(actionId, out var row) ||
                ReadAnimationText(row, 0) is not { Length: > 0 } name)
                return null;

            return ReadActionBarAction(row, actionId, name, level);
        }
    }

    private GameActionBarAction ReadActionBarAction(Lumina.Excel.RawRow row, uint actionId, string name, byte level)
    {
        var proc = (ushort)row.ReadColumn(46);
        var statuses = proc != 0 ? GetVerifiedRawSheet("ActionProcStatus", "d870e208") : null;
        uint procStatusId = statuses != null && statuses.TryGetRow(proc, out var status)
            ? (ushort)status.ReadColumn(0) : 0u;
        var additionalGroup = (byte)row.ReadColumn(42);
        var charges = Math.Max((byte)1, (byte)row.ReadColumn(43));
        if (actionId == 16010)
            charges = (byte)(ReadActionBarTraitValue(256, level) ?? ReadActionBarTraitValue(254, level) ?? charges);
        var recast = ReadActionBarPrimaryRecast(actionId, (ushort)row.ReadColumn(40), level);
        return new(actionId, name, ReadActionBarIcon(row, 2), (ushort)row.ReadColumn(38) / 10d,
            recast, (byte)row.ReadColumn(41), additionalGroup,
            ReadActionBarAdditionalRecast(actionId, additionalGroup, charges), charges,
            (ushort)row.ReadColumn(36), (bool)row.ReadColumn(37), procStatusId);
    }

    private double ReadActionBarPrimaryRecast(uint actionId, ushort basicRecast, byte level)
    {
        // 固定舞步时长由舞者的专用分支从 ActionParam 读取。
        return actionId switch
        {
            >= 15999 and <= 16002 => (ReadActionBarParam(63) ?? basicRecast) / 10d,
            16003 or 16004 or >= 16191 and <= 16196 => (ReadActionBarParam(65) ?? basicRecast) / 10d,
            16012 => (basicRecast + (ReadActionBarTraitValue(456, level) ?? 0)) / 10d,
            7561 => (basicRecast + (ReadActionBarTraitValue(644, level) ?? 0)) / 10d,
            _ => basicRecast / 10d,
        };
    }

    private double ReadActionBarAdditionalRecast(uint actionId, byte group, byte charges)
    {
        // 7.58 的额外组 51、52、71–73 是多充能动作的一秒间隔。
        if (group is 51 or 52 or 71 or 72 or 73) return charges > 1 ? 1d : 0d;
        if (group != GameActionBarAction.GlobalCooldownGroup) return 0d;

        // ActionManager 的额外复唱分支读取 ActionParam，再应用角色当前的速度与状态。
        var paramId = actionId switch
        {
            15997 or 15998 or 17766 or 17824 => 64u,
            2259 or 2261 or 2263 => 38u,
            _ => 0u,
        };
        return (ReadActionBarParam(paramId) ?? 25) / 10d;
    }

    private (short Value, short ValuePvP)? ReadActionParam(uint paramId) =>
        GetVerifiedRawSheet("ActionParam", "8795cd75") is { } parameters && parameters.TryGetRow(paramId, out var row)
            ? ((short)row.ReadColumn(0), (short)row.ReadColumn(1)) : null;

    private int? ReadActionBarParam(uint paramId) => paramId == 0 ? null : ReadActionParam(paramId)?.Value;

    private int? ReadActionBarTraitValue(uint traitId, byte level) =>
        GetVerifiedRawSheet("Trait", "e8360975") is { } traits && traits.TryGetRow(traitId, out var row) &&
        (byte)row.ReadColumn(5) <= level ? (short)row.ReadColumn(7) : null;
}
