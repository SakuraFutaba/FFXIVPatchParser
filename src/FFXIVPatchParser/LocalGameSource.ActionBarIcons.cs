using Lumina.Excel;

namespace FFXIVPatchParser;

public sealed record GameActionBarCommand(uint IconId, string Name, string TypeLabel)
{
    public bool HighQuality { get; init; }
}
public sealed record GameActionBarJob(int Id, string Name, string? Abbreviation = null);
public sealed record GameActionBarRecast(string Name, uint IconId, double DurationSeconds);

public sealed partial class LocalGameSource
{
    // 热键栏类型取自 HotbarSlotType。列号与签名已用国服简中 7.58 的 EXH 核对。
    public GameActionBarCommand? DescribeActionBarCommand(byte type, uint id)
    {
        if (id == 0) return null;
        var (sheet, signature, nameColumn, iconColumn, label) = type switch
        {
            1 => ("Action", "c5217018", 0, 2, "技能"),
            2 => ("Item", "e9a33c9d", 9, 10, "道具"),
            4 => ("EventItem", "2a1d4fb2", 0, 10, "任务道具"),
            6 => ("Emote", "aff5d14e", 0, 20, "情感动作"),
            9 => ("CraftAction", "6057073b", 0, 4, "制作技能"),
            10 => ("GeneralAction", "2d414d58", 0, 7, "通用技能"),
            12 => ("MainCommand", "c6604a03", 5, 0, "主菜单指令"),
            13 => ("Companion", "eaeebef0", 0, 28, "宠物"),
            17 => ("Mount", "5b89058f", 0, 30, "坐骑"),
            _ => ("", "", 0, 0, ""),
        };
        if (sheet.Length == 0) return null;

        // 快捷栏用 1,000,000 的编号偏移区分同一道具的 HQ 版本。
        bool highQuality = type == 2 && id is > 1_000_000 and < 2_000_000;
        if (highQuality) id -= 1_000_000;
        lock (gate)
        {
            var rows = GetVerifiedRawSheet(sheet, signature);
            if (rows is null || !rows.TryGetRow(id, out var row)) return null;
            var name = ReadAnimationText(row, nameColumn);
            var icon = ReadActionBarIcon(row, iconColumn);
            if (name is null && icon == 0) return null;
            return new(icon, name ?? "", label) { HighQuality = highQuality };
        }
    }

    public GameActionBarCommand? DescribeActionBarMacroIcon(string category, string name)
    {
        category = category.Trim().ToLowerInvariant();
        name = name.Trim();
        if (name.Length == 0) return null;
        var (sheet, signature, nameColumn, iconColumn, label) = category switch
        {
            "action" => ("Action", "c5217018", 0, 2, "技能"),
            "emote" => ("Emote", "aff5d14e", 0, 20, "情感动作"),
            "marking" => ("Marker", "30ebf383", 2, 0, "标记"),
            _ => ("", "", 0, 0, ""),
        };
        if (sheet.Length == 0) return null;
        lock (gate)
        {
            if (sheet == "Marker") name = ResolveActionBarMarkingAlias(name);
            var rows = GetVerifiedRawSheet(sheet, signature);
            if (rows is null) return null;
            var matches = FindActionBarMacroIcons(rows, name, nameColumn, iconColumn, label).Take(2).ToArray();
            if (matches.Length != 0) return matches is [{ IconId: > 0 } match] ? match : null;
            if (category != "emote") return null;

            // 日文快照与国服简中均核对同一 Emote 行及图标。
            // xivapi/ffxiv-datamining a9f3a282a0e6070fdc0469b6d4e3e7ea17e16edf csv/ja/Emote.csv
            var (id, icon) = name switch
            {
                "さようなら" => (15u, 246215u),
                "挨拶する" => (172u, 246336u),
                _ => (0u, 0u),
            };
            return id != 0 && DescribeActionBarCommand(6, id) is { } emote && emote.IconId == icon ? emote : null;
        }
    }

    public GameActionBarCommand? DescribeActionBarAutoTranslatedMacroIcon(string category, int group, uint key)
    {
        if (group != 22 || !category.Trim().Equals("action", StringComparison.OrdinalIgnoreCase)) return null;
        lock (gate)
        {
            var name = ReadActionBarCompletionName(group, key);
            var actions = GetVerifiedRawSheet("Action", "c5217018");
            if (name is null || actions is null) return null;
            var matches = FindActionBarMacroIcons(actions, name, 0, 2, "技能").Take(2).ToArray();
            if (matches.Length != 0) return matches is [{ IconId: > 0 } match] ? match : null;
            var general = GetVerifiedRawSheet("GeneralAction", "2d414d58");
            return general is not null &&
                FindActionBarMacroIcons(general, name, 0, 7, "通用技能").Take(2).ToArray() is [{ IconId: > 0 } command]
                ? command : null;
        }
    }

    private static IEnumerable<GameActionBarCommand> FindActionBarMacroIcons(ExcelSheet<RawRow> rows,
        string name, int nameColumn, int iconColumn, string label)
    {
        foreach (var row in rows)
        {
            if (ReadAnimationText(row, nameColumn) is { } rowName &&
                string.Equals(rowName, name, StringComparison.OrdinalIgnoreCase))
                yield return new(ReadActionBarIcon(row, iconColumn), rowName, label);
        }
    }

    private string ResolveActionBarMarkingAlias(string name)
    {
        // 已核对的英文及简中参数成对出现在这些 TextCommandParam 行。
        var rows = GetVerifiedRawSheet("TextCommandParam", "debb20e3");
        if (rows is null) return name;
        ReadOnlySpan<uint> aliasRows = [82, 84, 86, 88, 90, 94, 96, 98, 102, 104, 106, 108, 110, 112, 476, 478, 480];
        foreach (var id in aliasRows)
        {
            if (rows.TryGetRow(id, out var alias) &&
                string.Equals(ReadAnimationText(alias, 0), name, StringComparison.OrdinalIgnoreCase) &&
                rows.TryGetRow(id + 1, out var localized))
                return ReadAnimationText(localized, 0) ?? name;
        }
        return name;
    }

    public string? ReadActionBarCompletionName(int group, uint key)
    {
        lock (gate)
        {
            var rows = GetVerifiedRawSheet("Completion", "2e6c55a3");
            return rows is not null && rows.TryGetRow(key, out var row) &&
                row.ReadColumn(0) is ushort rowGroup && rowGroup == group ? ReadAnimationText(row, 3) : null;
        }
    }

    public GameActionBarRecast? ReadActionBarRecast(uint actionId)
    {
        lock (gate)
        {
            var rows = GetVerifiedRawSheet("Action", "c5217018");
            if (rows is null || !rows.TryGetRow(actionId, out var row) || ReadAnimationText(row, 0) is not { } name ||
                row.ReadColumn(40) is not ushort recast)
                return null;
            return new(name, ReadActionBarIcon(row, 2), recast / 10.0);
        }
    }

    private static uint ReadActionBarIcon(RawRow row, int column) => row.ReadColumn(column) switch
    {
        ushort value => value,
        uint value => value,
        int value when value > 0 => (uint)value,
        _ => 0u,
    };

    public IReadOnlyList<GameActionBarJob> ListActionBarJobs()
    {
        lock (gate)
        {
            var rows = GetVerifiedRawSheet("ClassJob", "a540f082");
            if (rows is null) return [];

            var jobs = new List<GameActionBarJob>();
            foreach (var row in rows)
            {
                if (row.RowId is > 0 and <= int.MaxValue && ReadAnimationText(row, 0) is { } name)
                    jobs.Add(new((int)row.RowId, name, ReadAnimationText(row, 1)));
            }
            return jobs;
        }
    }
}
