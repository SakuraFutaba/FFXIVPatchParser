using Lumina.Excel;

namespace FFXIVPatchParser;

public sealed partial class LocalGameSource
{
    private readonly Dictionary<string, ExcelSheet<RawRow>?> benchmarkPresentationSheets = new();

    public (string Name, uint Icon)? ReadBenchmarkPresentation(string sheet, uint id)
    {
        var hash = sheet switch { "Action" => "c5217018", "Status" => "d66a51d6", "Trait" => "e8360975", _ => null };
        if (hash == null) return null;
        lock (gate)
        {
            if (!benchmarkPresentationSheets.TryGetValue(sheet, out var data))
                benchmarkPresentationSheets[sheet] = data = GetVerifiedRawSheet(sheet, hash);
            if (data == null || !data.TryGetRow(id, out var row)) return null;
            return (ReadAnimationText(row, 0) ?? "", ReadActionBarIcon(row, sheet == "Trait" ? 1 : 2));
        }
    }
}
