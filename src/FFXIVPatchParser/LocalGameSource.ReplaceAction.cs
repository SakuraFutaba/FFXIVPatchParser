using Lumina.Data.Structs.Excel;
using Lumina.Excel;

namespace FFXIVPatchParser;

public sealed record GameActionReplacementRule(uint ActionId, int RuleIndex, sbyte Type, short Parameter, int ReplacementActionId);

public sealed partial class LocalGameSource
{
    /// <summary>读取职业的替换规则，保留组合顺序与原始条件值。</summary>
    public IReadOnlyList<GameActionReplacementRule> ReadActionReplacementRules(uint classJobId, bool pvp = false)
    {
        lock (gate)
        {
            if (!SheetNames.Contains("ReplaceAction") || GetVerifiedRawSheet("ClassJob", "a540f082") is not { } jobs ||
                !jobs.TryGetRow(classJobId, out var job) || job.ReadColumn(pvp ? 24 : 23) is not int groupId || groupId <= 0)
                return [];

            try
            {
                var (header, language) = ReadSheetHeader("ReplaceAction");
                if (header.Header.Variant != ExcelVariant.Subrows ||
                    !header.GetColumnsHashString().Equals("fdfdd803", StringComparison.OrdinalIgnoreCase) ||
                    !game.Excel.GetSubrowSheet<RawSubrow>(language, "ReplaceAction").TryGetRow((uint)groupId, out var rows))
                    return [];

                var rules = new List<GameActionReplacementRule>();
                foreach (var row in rows)
                {
                    if (row.ReadColumn(0) is not int actionId || actionId <= 0) continue;
                    for (int rule = 0; rule < 4; rule++)
                    {
                        int column = 1 + rule * 3;
                        if (row.ReadColumn(column) is not sbyte type || type == 0) continue;
                        rules.Add(new((uint)actionId, rule, type, (short)row.ReadColumn(column + 1), (int)row.ReadColumn(column + 2)));
                    }
                }
                return rules;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
            {
                return [];
            }
        }
    }
}
