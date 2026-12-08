using System.Text.Json;

namespace FFXIVPatchParser;

public sealed partial class LocalGameSource
{
    private static readonly Lazy<Dictionary<uint, string>> FunctionAgentNames =
        new(() => ReadFunctionSymbolNames("FunctionAgentIds"));
    private static readonly Lazy<Dictionary<uint, string>> FunctionConditionNames =
        new(() => ReadFunctionSymbolNames("FunctionConditions"));

    private static Dictionary<uint, string> ReadFunctionSymbolNames(string resourceName)
    {
        using var stream = typeof(LocalGameSource).Assembly.GetManifestResourceStream(
            $"FFXIVPatchParser.Definitions.{resourceName}.json")!;
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty("entries").Deserialize<Dictionary<uint, string>>() ?? [];
    }

    public static string? ReadFunctionReferenceSymbolLabel(string kind, uint id) => kind switch
    {
        "AgentId" => FunctionAgentNames.Value.GetValueOrDefault(id),
        "Condition" => FunctionConditionNames.Value.GetValueOrDefault(id),
        "ConfigOption" => ClientStructCatalog.Find("Client::UI::Misc::ConfigOption")?.Values
            .FirstOrDefault(value => uint.TryParse(value.Value, out uint option) && option == id)?.Name,
        _ => null
    };

    public string? ReadFunctionReferenceLabel(string kind, uint id)
    {
        if (ReadFunctionReferenceSymbolLabel(kind, id) is { } symbol) return symbol;
        if (kind == "Permission")
        {
            lock (gate) return ReadPermissionReference(id);
        }
        if (kind == "ActionParam")
        {
            lock (gate)
            {
                if (ReadActionParam(id) is not { } row) return null;
                return $"Value = {row.Value}\nValuePvP = {row.ValuePvP}" +
                    (row.ValuePvP == short.MinValue ? $"（PvP 沿用 Value，取 {row.Value}）" : "（PvP 取此值）");
            }
        }
        var (sheet, signature, column) = kind switch
        {
            "LogMessage" => ("LogMessage", "8a9fe863", 5),
            "ClassJobCategory" => ("ClassJobCategory", "6733e334", 0),
            "ClassJob" => ("ClassJob", "a540f082", 0),
            "Action" => ("Action", "c5217018", 0),
            "Status" => ("Status", "d66a51d6", 0),
            "Trait" => ("Trait", "e8360975", 0),
            "Item" => ("Item", "e9a33c9d", 9),
            "EventItem" => ("EventItem", "2a1d4fb2", 0),
            "GeneralAction" => ("GeneralAction", "2d414d58", 0),
            "BuddyAction" => ("BuddyAction", "9a695bec", 0),
            "PetAction" => ("PetAction", "5e492849", 0),
            "BgcArmyAction" => ("BgcArmyAction", "62947e52", 1),
            "FieldMarker" => ("FieldMarker", "23003392", 3),
            _ => ("", "", 0)
        };
        if (sheet.Length == 0) return null;
        lock (gate)
            return GetVerifiedRawSheet(sheet, signature) is { } rows && rows.TryGetRow(id, out var row)
                ? ReadAnimationText(row, column) : null;
    }

    private string? ReadPermissionReference(uint id)
    {
        // UInt8 条件编号直接索引这份 EXH 的 112 个 Bool 列。
        const int conditionCount = 112;
        if (GetVerifiedRawSheet("Permission", "a2e64547") is not { } rows || !rows.TryGetRow(id, out var row)) return null;
        int allowed = Enumerable.Range(0, conditionCount).Count(column => row.ReadColumn(column) is true);
        int[] common = [2, 4, 26, 27, 87, 94];
        var permitted = common.Where(column => row.ReadColumn(column) is true).Select(Name);
        var denied = common.Where(column => row.ReadColumn(column) is false).Select(Name);
        var lines = new List<string> { $"允许 {allowed} 项状态，拦截 {conditionCount - allowed} 项。" };
        if (permitted.Any()) lines.Add("常见允许项：" + string.Join("、", permitted));
        if (denied.Any()) lines.Add("常见拦截项：" + string.Join("、", denied));
        return string.Join('\n', lines);

        static string Name(int column) => FunctionConditionNames.Value.GetValueOrDefault((uint)column) ?? $"第 {column} 列";
    }
}
