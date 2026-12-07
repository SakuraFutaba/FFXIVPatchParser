using System.Globalization;
using System.Text;
using Lumina.Excel;
using Lumina.Text.Expressions;
using Lumina.Text.Payloads;
using Lumina.Text.ReadOnly;

namespace FFXIVPatchParser;

public enum GameActionDetailKind { Action, Status, Trait, ClassJob }

public sealed record GameActionDetailText(string Text, uint? Rgba);

public sealed record GameActionDetailReference(GameActionDetailKind Kind, uint Id, string Name, uint Icon);

public sealed record GameActionDetail(GameActionDetailKind Kind, uint Id, string Name, uint Icon, string Category,
    byte Level, string? Job, double? CastSeconds, double? RecastSeconds, int? Range, int? Radius,
    IReadOnlyList<GameActionDetailText> Description, bool HasUnresolvedText)
{
    public bool UsesMainHandRange { get; init; }
    public uint UnlockJobIcon { get; init; }
    public byte? MaxCharges { get; init; }
    public GameActionDetailReference? ComboAction { get; init; }
    public GameActionDetailReference? RequiredStatus { get; init; }
}

public sealed partial class LocalGameSource
{
    public GameActionDetail? ReadActionDetail(GameActionDetailKind kind, uint id, int theme = 0, uint previewJob = 0) =>
        ReadActionDetail(kind, id, theme, previewJob, includeUnnamed: false);

    public GameActionDetail? ReadActionDetail(GameActionDetailKind kind, uint id, int theme, uint previewJob, bool includeUnnamed)
    {
        lock (gate)
        {
            var (sheet, signature) = kind switch
            {
                GameActionDetailKind.Action => ("Action", "c5217018"),
                GameActionDetailKind.Status => ("Status", "d66a51d6"),
                GameActionDetailKind.Trait => ("Trait", "e8360975"),
                GameActionDetailKind.ClassJob => ("ClassJob", "a540f082"),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            if (GetVerifiedRawSheet(sheet, signature) is not { } rows || !rows.TryGetRow(id, out var row))
            {
                var craft = kind == GameActionDetailKind.Action ? ReadCraftActionDetail(id, theme, previewJob) : null;
                return craft ?? (includeUnnamed ? ReadBenchmarkActionDetail(kind, sheet, id) : null);
            }

            string name = ReadAnimationText(row, 0) ?? "";
            if (name.Length == 0)
            {
                var craft = kind == GameActionDetailKind.Action ? ReadCraftActionDetail(id, theme, previewJob) : null;
                if (craft != null || !includeUnnamed) return craft;
            }

            if (kind == GameActionDetailKind.ClassJob)
                return new(kind, id, name, name.Length != 0 && id is > 0 and < 100 ? 62000 + id : 0, "职业", 0, null,
                    null, null, null, null, [], false);

            var colors = GetVerifiedRawSheet("UIColor", "182f49e3");
            if (kind == GameActionDetailKind.Status)
            {
                var statusText = ReadActionDetailText(row.ReadColumn(1), colors, theme, previewJob);
                return new(kind, id, name, ReadActionBarIcon(row, 2), "状态", 0, null, null, null, null, null,
                    statusText.Text ?? [], statusText.Unresolved);
            }

            string? NameOf(string nameSheet, string nameSignature, uint nameId) => nameId > 0 &&
                GetVerifiedRawSheet(nameSheet, nameSignature) is { } names && names.TryGetRow(nameId, out var nameRow)
                    ? ReadAnimationText(nameRow, 0) : null;
            uint jobId = kind == GameActionDetailKind.Trait ? (byte)row.ReadColumn(3) :
                row.ReadColumn(10) is sbyte actionJob && actionJob > 0 ? (byte)actionJob : 0u;
            string? job = NameOf("ClassJob", "a540f082", jobId);
            if (kind == GameActionDetailKind.Action && GetVerifiedRawSheet("ClassJobCategory", "6733e334") is { } categories &&
                categories.TryGetRow((byte)row.ReadColumn(50), out var categoryRow))
            {
                if (ReadAnimationText(categoryRow, 0) is { Length: > 0 } categoryName) job = categoryName;
                if (categoryRow.RowId != 1 && GetVerifiedRawSheet("ClassJob", "a540f082") is { } jobs)
                {
                    // 此 EXH 的职业布尔列从第 1 列起按职业编号排列。
                    var compatible = jobs.Where(candidate => candidate.RowId is > 0 and < 46 &&
                            categoryRow.ReadColumn((int)candidate.RowId + 1) is true)
                        .Select(candidate => (Id: candidate.RowId, Name: ReadAnimationText(candidate, 0)))
                        .Where(candidate => !string.IsNullOrEmpty(candidate.Name)).ToArray();
                    if (compatible.Length > 0) job = string.Join(" ", compatible.Select(candidate => candidate.Name));
                    if (jobId == 0 && compatible.Length == 1) jobId = compatible[0].Id;
                    if (jobId == 0 && compatible.Any(candidate => candidate.Id == previewJob)) jobId = previewJob;
                }
            }
            uint unlockJobIcon = jobId is > 0 and < 46 ? 62000 + jobId : 0;
            var description = GetVerifiedRawSheet(sheet + "Transient", "debb20e3") is { } transient && transient.TryGetRow(id, out var textRow)
                ? ReadActionDetailText(textRow.ReadColumn(0), colors, theme, jobId == 0 ? previewJob : jobId) : default;
            var segments = description.Text ?? [];

            if (kind == GameActionDetailKind.Trait)
                return new(kind, id, name, ReadActionBarIcon(row, 1), "特性", (byte)row.ReadColumn(5), job,
                    null, null, null, null, segments, description.Unresolved) { UnlockJobIcon = unlockJobIcon };

            var category = NameOf("ActionCategory", "debb20e3", (byte)row.ReadColumn(3)) ?? "技能";
            int distance = (sbyte)row.ReadColumn(15);
            int effectRange = (byte)row.ReadColumn(29);
            var action = ReadActionBarAction(row, id, name, 100);
            return new(kind, id, name, ReadActionBarIcon(row, 2), category, (byte)row.ReadColumn(12), job,
                action.CastSeconds, action.RecastSeconds, distance < 0 ? null : distance,
                effectRange, segments, description.Unresolved)
            {
                UsesMainHandRange = distance == -1,
                UnlockJobIcon = unlockJobIcon,
                MaxCharges = action.MaxCharges > 1 ? action.MaxCharges : null,
                ComboAction = ReadActionDetailReference(GameActionDetailKind.Action, action.ComboActionId, rows),
                RequiredStatus = action.ProcStatusId == 0 ? null :
                    ReadActionDetailReference(GameActionDetailKind.Status, action.ProcStatusId,
                        GetVerifiedRawSheet("Status", "d66a51d6")),
            };
        }
    }

    private GameActionDetail? ReadBenchmarkActionDetail(GameActionDetailKind kind, string sheet, uint id)
    {
        var signature = kind switch
        {
            GameActionDetailKind.Action => "c1d64bf5",
            GameActionDetailKind.Status => "40da5869",
            GameActionDetailKind.ClassJob => "797fa8bf",
            _ => null
        };
        if (signature == null || GetVerifiedRawSheet(sheet, signature) is not { } rows || !rows.TryGetRow(id, out var row))
            return null;
        string name = ReadAnimationText(row, 0) ?? "";
        var (icon, category) = kind switch
        {
            GameActionDetailKind.Action => (ReadActionBarIcon(row, 2), "技能"),
            GameActionDetailKind.Status => (ReadActionBarIcon(row, 2), "状态"),
            _ => (name.Length != 0 && id is > 0 and < 100 ? 62000 + id : 0, "职业")
        };
        return new(kind, id, name, icon, category, 0, null, null, null, null, null, [], false);
    }

    private GameActionDetail? ReadCraftActionDetail(uint id, int theme, uint previewJob)
    {
        if (GetVerifiedRawSheet("CraftAction", "6057073b") is not { } rows || !rows.TryGetRow(id, out var row) ||
            ReadAnimationText(row, 0) is not { Length: > 0 } name) return null;

        // 制作技能说明直接存于本表，而普通技能的说明位于 ActionTransient。
        var description = ReadActionDetailText(row.ReadColumn(1), GetVerifiedRawSheet("UIColor", "182f49e3"), theme, previewJob);
        return new(GameActionDetailKind.Action, id, name, ReadActionBarIcon(row, 4), "制作技能", 0,
            null, null, null, null, null, description.Text ?? [], description.Unresolved);
    }

    private static GameActionDetailReference? ReadActionDetailReference(GameActionDetailKind kind, uint id,
        ExcelSheet<RawRow>? rows) => id != 0 && rows != null && rows.TryGetRow(id, out var row) &&
        ReadAnimationText(row, 0) is { Length: > 0 } name ? new(kind, id, name, ReadActionBarIcon(row, 2)) : null;

    private static (IReadOnlyList<GameActionDetailText>? Text, bool Unresolved) ReadActionDetailText(object value,
        ExcelSheet<RawRow>? colors, int theme, uint jobId)
    {
        if (value is not ReadOnlySeString text) return ([], false);
        var result = new List<GameActionDetailText>();
        var colorStack = new Stack<uint?>();
        uint? color = null;
        bool unresolved = false;
        Append(text, 0);
        return (result, unresolved);

        void Append(ReadOnlySeString contents, int depth)
        {
            if (depth >= 16) { unresolved = true; return; }
            foreach (var payload in contents)
            {
                if (payload.Type == ReadOnlySePayloadType.Text)
                {
                    result.Add(new(Encoding.UTF8.GetString(payload.Body.Span), color));
                    continue;
                }
                if (payload.Type != ReadOnlySePayloadType.Macro) continue;
                switch (payload.MacroCode)
                {
                    case MacroCode.NewLine: result.Add(new("\n", color)); break;
                    case MacroCode.NonBreakingSpace: result.Add(new("\u00a0", color)); break;
                    case MacroCode.ColorType when payload.TryGetExpression(out var reference) && reference.TryGetUInt(out uint colorId):
                        if (colorId == 0) color = colorStack.TryPop(out var previous) ? previous : null;
                        else
                        {
                            colorStack.Push(color);
                            color = colors is not null && colors.TryGetRow(colorId, out var row) &&
                                row.ReadColumn(Math.Clamp(theme, 0, 5)) is uint rgba ? rgba : null;
                        }
                        break;
                    case MacroCode.If when payload.TryGetExpression(out var condition, out var yes, out var no) &&
                        Integer(condition, depth + 1) is uint flag:
                        AppendValue(flag != 0 ? yes : no, depth + 1);
                        break;
                    case MacroCode.Num when payload.TryGetExpression(out var number): AppendValue(number, depth + 1); break;
                    case MacroCode.EdgeColorType or MacroCode.SoftHyphen: break;
                    default: unresolved = true; break;
                }
            }
        }

        void AppendValue(ReadOnlySeExpression expression, int depth)
        {
            if (expression.TryGetString(out var nested)) Append(nested, depth);
            else if (Integer(expression, depth) is uint number) result.Add(new(unchecked((int)number).ToString(CultureInfo.InvariantCulture), color));
            else unresolved = true;
        }

        uint? Integer(ReadOnlySeExpression expression, int depth)
        {
            if (depth >= 16) return null;
            if (expression.TryGetUInt(out uint number)) return number;
            // 68 是职业 ID，69 是角色等级，72 是同步后等级。离线详情按 100 级解释。
            if (expression.TryGetParameterExpression(out var parameterType, out var index) &&
                parameterType == (byte)ExpressionType.GlobalNumber && index.TryGetUInt(out uint global))
                return global switch { 68 when jobId > 0 => jobId, 69 or 72 => 100u, _ => null };
            if (!expression.TryGetBinaryExpression(out var op, out var left, out var right) ||
                Integer(left, depth + 1) is not uint a || Integer(right, depth + 1) is not uint b) return null;
            return (ExpressionType)op switch
            {
                ExpressionType.Equal => a == b ? 1u : 0u,
                ExpressionType.NotEqual => a != b ? 1u : 0u,
                ExpressionType.GreaterThan => a > b ? 1u : 0u,
                ExpressionType.GreaterThanOrEqualTo => a >= b ? 1u : 0u,
                ExpressionType.LessThan => a < b ? 1u : 0u,
                ExpressionType.LessThanOrEqualTo => a <= b ? 1u : 0u,
                _ => null
            };
        }
    }
}
