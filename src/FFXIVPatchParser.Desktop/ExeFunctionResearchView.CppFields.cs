using System.Text.RegularExpressions;

namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    internal sealed record CppFieldLookup(string Sheet, int Offset, int Width, uint? Mask = null);
    internal sealed record CppFieldCard(string Title, string Detail, ExeTableReference Table);

    private const string RowIdentifier = @"[A-Za-z_]\w*";
    private const string SimpleRowSheets = "Action|Status|Trait|ClassJob|ClassJobCategory|ActionCategory|Item|EventItem|GeneralAction|LogMessage|Permission|Mount|Ornament|BuddyAction|PetAction|FieldMarker|BgcArmyAction";
    private const string FieldNumber = @"(?:0[xX][\da-fA-F']+|0[bB][01']+|[0-9][0-9']*)[uUlL]*";
    private static readonly Regex RowPointerDeclaration = new(
        $@"\b(?:(?:Component::Exd::Sheets::)(?<sheet>{RowIdentifier})|(?<!::)(?<sheet>{SimpleRowSheets}))\s*(?:const\s*)?\*\s*(?:const\s+)?(?<var>{RowIdentifier})\b");
    private static readonly Regex RowAssignment = new($@"(?<![\w.>])(?<var>{RowIdentifier})\s*=(?!=)\s*(?<value>[^;]*)");
    private static readonly Regex RowGetter = new(
        $@"^(?:(?:[\w:]+::)?Get(?<sheet>{RowIdentifier})Row|Read(?<sheet>{SimpleRowSheets}))\s*\(");
    private static readonly Regex FieldRead = new(
        $@"\bRead(?<type>[UIS](?:8|16|32|64)|F32|F64|Float|Double)\s*\(\s*(?<var>{RowIdentifier})\s*,\s*(?<offset>{FieldNumber})\s*\)");
    private static readonly Regex FieldMask = new($@"^\s*&\s*(?<mask>{FieldNumber})\s*(?=$|[);,=!])");

    private static string StripFieldReadTrivia(string line) =>
        CodeWords.Replace(line, m => m.Groups["word"].Success ? m.Value : new string(' ', m.Length));

    internal static IReadOnlyDictionary<string, string> FindCppRowTypes(IEnumerable<string> lines)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        void Bind(string variable, string sheet)
        {
            if (result.TryGetValue(variable, out var prior) && prior != sheet) ambiguous.Add(variable);
            else result[variable] = sheet;
        }
        foreach (string raw in lines)
        {
            string line = StripFieldReadTrivia(raw);
            foreach (Match match in RowPointerDeclaration.Matches(line))
                Bind(match.Groups["var"].Value, match.Groups["sheet"].Value);
            foreach (Match match in RowAssignment.Matches(line))
            {
                string variable = match.Groups["var"].Value;
                string value = match.Groups["value"].Value.Trim();
                var getter = RowGetter.Match(value);
                if (getter.Success) Bind(variable, getter.Groups["sheet"].Value);
                else if (value is not ("nullptr" or "NULL" or "0")) ambiguous.Add(variable);
            }
        }
        foreach (string variable in ambiguous) result.Remove(variable);
        return result;
    }

    internal static CppFieldLookup? FindCppFieldLookup(string text, int column, IReadOnlyDictionary<string, string> types)
        => ParseCppFieldLookups(text, types, column).FirstOrDefault();

    internal static IEnumerable<CppFieldLookup> FindCppFieldLookups(string text, IReadOnlyDictionary<string, string> types)
        => ParseCppFieldLookups(text, types, null);

    private static IEnumerable<CppFieldLookup> ParseCppFieldLookups(string text, IReadOnlyDictionary<string, string> types, int? column)
    {
        string code = StripFieldReadTrivia(text);
        foreach (Match match in FieldRead.Matches(code))
        {
            var offset = match.Groups["offset"];
            if (column.HasValue && (column.Value < offset.Index || column.Value >= offset.Index + offset.Length)) continue;
            if (!types.TryGetValue(match.Groups["var"].Value, out string? sheet) ||
                !TryCodeNumber(offset.Value, out uint address) || address > int.MaxValue) continue;
            int width = match.Groups["type"].Value switch
            {
                "U8" or "I8" or "S8" => 1,
                "U16" or "I16" or "S16" => 2,
                "U32" or "I32" or "S32" or "Float" or "F32" => 4,
                _ => 8
            };
            var mask = FieldMask.Match(code[(match.Index + match.Length)..]);
            yield return new(sheet, (int)address, width,
                mask.Success && TryCodeNumber(mask.Groups["mask"].Value, out uint bits) ? bits : null);
        }
    }

    internal static CppFieldCard? ReadCppFieldCard(LocalGameSource? game, CppFieldLookup lookup)
    {
        var layout = game?.ReadExcelStruct(lookup.Sheet);
        long end = (long)lookup.Offset + lookup.Width;
        if (layout?.Size is not int size || lookup.Offset < 0 || lookup.Width <= 0 || end > size) return null;
        var fields = layout.Fields.Where(f => f.Offset < end && (long)f.Offset + f.Size > lookup.Offset).ToArray();
        if (fields.Length == 0) return null;
        string address = $"{lookup.Sheet} +0x{lookup.Offset:X2}";
        if (fields.Length == 1 && fields[0].Offset == lookup.Offset && fields[0].Size == lookup.Width)
        {
            var field = fields[0];
            if (lookup.Mask is uint mask && field.Bits.FirstOrDefault(candidate => (1u << candidate.Offset) == mask) is { } bit)
                return new($"{address} · {bit.Name}", $"{field.Name} 的第 {bit.Offset} 位（掩码 0x{mask:X2}）。{bit.Description}",
                    new(lookup.Sheet, Column: bit.ExcelColumn));
            string flags = field.Bits.Count == 0 ? "" : " " + string.Join("、", field.Bits.Select(b => $"位 {b.Offset} {b.Name}"));
            return new($"{address} · {field.Name}", $"{field.Type}，{lookup.Width} 字节。{field.Description}{flags}",
                new(lookup.Sheet, Column: field.ExcelColumn));
        }
        string covered = string.Join("、", fields.Select(f => $"{f.Name}（+0x{f.Offset:X2}，{f.Size} 字节）"));
        return new($"{address} · {lookup.Width} 字节", $"读取 +0x{lookup.Offset:X2} 至 +0x{end - 1:X2}，涉及 {covered}。", new(lookup.Sheet));
    }
}
