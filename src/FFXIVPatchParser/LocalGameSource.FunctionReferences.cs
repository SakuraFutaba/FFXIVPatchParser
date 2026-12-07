using System.Text.Json;

namespace FFXIVPatchParser;

public sealed partial class LocalGameSource
{
    private static readonly Lazy<Dictionary<uint, string>> FunctionAgentNames = new(() =>
    {
        using var stream = typeof(LocalGameSource).Assembly.GetManifestResourceStream("FFXIVPatchParser.Definitions.FunctionAgentIds.json")!;
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty("entries").Deserialize<Dictionary<uint, string>>() ?? [];
    });

    public string? ReadFunctionReferenceLabel(string kind, uint id)
    {
        if (kind == "AgentId") return FunctionAgentNames.Value.GetValueOrDefault(id);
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
            _ => ("", "", 0)
        };
        if (sheet.Length == 0) return null;
        lock (gate)
            return GetVerifiedRawSheet(sheet, signature) is { } rows && rows.TryGetRow(id, out var row)
                ? ReadAnimationText(row, column) : null;
    }
}
