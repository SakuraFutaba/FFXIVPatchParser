using Iced.Intel;

namespace FFXIVPatchParser;

public sealed record ClientExcelGetter(uint Rva, string Sheet, string Suffix, uint SheetId);

public sealed partial class ClientFunctionIndex
{
    private IReadOnlyDictionary<uint, ClientExcelGetter> excelGetters = new Dictionary<uint, ClientExcelGetter>();
    private IReadOnlyDictionary<uint, string> excelGetterNames = new Dictionary<uint, string>();
    private IReadOnlyDictionary<uint, string> inlineExcelSheets = new Dictionary<uint, string>();
    public IEnumerable<ClientExcelGetter> ExcelGetters => excelGetters.Values;

    private bool MatchesGameSource(LocalGameSource game) => game.FindGameExecutable() is { } path &&
        string.Equals(executablePath, Path.GetFullPath(path), OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private void BindExcelGetters(LocalGameSource game, CancellationToken token)
    {
        if (ReadGameExcelTypes(game, token).FirstOrDefault(type => type.QualifiedName == "Component::Exd::SheetsEnum") is not { } sheets) return;
        var ids = SheetIds(sheets);
        var getters = FindExcelGetters(ids, token);
        excelGetters = getters.ToDictionary(getter => getter.Rva);
        excelGetterNames = getters.GroupBy(ExcelGetterName, StringComparer.Ordinal)
            .SelectMany(group => group.Select((entry, index) => (entry.Rva, Name: index == 0 ? group.Key : $"{group.Key}_{index + 1}")))
            .ToDictionary(entry => entry.Rva, entry => entry.Name);
        inlineExcelSheets = FindInlineExcelSheets(ids, token);
        DirectoryFunctions = BuildDirectory();
    }

    private static IReadOnlyList<ClientStructDefinition> ReadGameExcelTypes(LocalGameSource? game, CancellationToken token)
    {
        try { return game?.ReadExcelStructs(token) ?? []; }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException) { return []; }
    }

    private static Dictionary<uint, string> SheetIds(ClientStructDefinition sheets) => sheets.Values
        .GroupBy(value => uint.Parse(value.Value, System.Globalization.CultureInfo.InvariantCulture))
        .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.First().Name);

    private static string ExcelGetterName(ClientExcelGetter getter) => $"Component.Exd.ExdModule.Get{getter.Sheet}{getter.Suffix}";

    private static readonly (string Pattern, int ImmediateOffset)[] InlineExcelPatterns =
    [
        ("48 8B 05 ? ? ? ? BA ? ? ? ? 48 8B 88 40 2B 00 00", 8),
        ("48 8B 05 ? ? ? ? BA ? ? ? ? 44 0F", 8),
        ("48 8B 05 ? ? ? ? 44 8B C1 8B DA BA", 13),
        ("48 8B 05 ? ? ? ? 44 8B C1 BA", 11),
        ("48 8B 05 ? ? ? ? 44 8B CA 44 8B C1 48 C7 44 24 ? ? ? ? ? BA", 23),
        ("48 8B 05 ? ? ? ? 44 8B C1 84 D2 BA", 13),
        ("48 8B 05 ? ? ? ? 44 8B C1 44 0F ? CA BA", 15),
        ("48 8B 05 ? ? ? ? 44 8D 81 ? ? ? ? BA", 15)
    ];

    private Dictionary<uint, string> FindInlineExcelSheets(IReadOnlyDictionary<uint, string> sheets, CancellationToken token)
    {
        var result = new Dictionary<uint, string>();
        foreach (var (pattern, immediate) in InlineExcelPatterns)
            foreach (var hit in FindBinaryPattern(pattern, true, int.MaxValue, token))
            {
                if (hit.Rva is not uint start || !Map(start, true, out int offset, out int available) || available < immediate + 4) continue;
                var decoder = Decoder.Create(64, new ByteArrayCodeReader(image, offset, immediate + 4));
                decoder.IP = start;
                while (decoder.IP < start + (uint)immediate + 4)
                {
                    decoder.Decode(out var instruction);
                    if (instruction.IsInvalid) break;
                    if (instruction.IP == start + (uint)immediate - 1 && instruction.Code == Code.Mov_r32_imm32 &&
                        instruction.Op0Register == Register.EDX && sheets.TryGetValue(instruction.Immediate32, out string? sheet))
                        result.TryAdd((uint)instruction.IP, sheet);
                }
            }
        return result;
    }

    // FFCS ida/ffxiv_exdgetters.py 的入口特征。字段含义由当前客户端的 EXL 表号确定。
    private static readonly (string Pattern, string Suffix)[] ExcelGetterPatterns =
    [
        ("48 83 EC 28 48 8B 05 ? ? ? ? 44 8B C1 BA ? ? ? ? 48 8B 88 ? ? ? ? E8", "Row"),
        ("48 83 EC 28 85 C9 74 20 48 8B 05 ? ? ? ? 44 8B C1 BA ? ? ? ? 48 8B 88 ? ? ? ? E8", "Row"),
        ("48 83 EC 28 48 8B 05 ? ? ? ? BA ? ? ? ? 44 0F B6 C1 48 8B 88 ? ? ? ? E8", "Row"),
        ("48 83 EC 28 48 8B 05 ? ? ? ? BA ? ? ? ? 44 0F B7 C1 48 8B 88 ? ? ? ? E8", "Row"),
        ("48 83 EC 28 48 8B 05 ? ? ? ? BA ? ? ? ? 44 0F B7 81 ? ? ? ? 48 8B 88 ? ? ? ? E8", "Row"),
        ("40 53 48 83 EC 20 48 8B 05 ? ? ? ? 44 8B C1 8B DA BA ? ? ? ? 48 8B 88 ? ? ? ? E8", "Row"),
        ("48 83 EC 28 48 8B 05 ? ? ? ? 44 8B C1 84 D2 BA ? ? ? ? 48 8B 88 ? ? ? ? 74 07 E8", "Row"),
        ("48 83 EC 38 48 8B 05 ? ? ? ? 44 8B CA 44 8B C1 48 C7 44 24 ? ? ? ? ? BA ? ? ? ? 48 C7 44 24 ? ? ? ? ? 48 8B 88 ? ? ? ? E8", "RowAndSubRowId"),
        ("48 83 EC 38 48 8B 05 ? ? ? ? 44 8B C1 44 0F ? CA BA ? ? ? ? 48 C7 44 24 28 ? ? ? ? 48 C7 44 24 20 ? ? ? ? 48 8B 88 ? ? ? ? E8", "RowAndSubRowId"),
        ("48 83 EC 28 48 8B 05 ? ? ? ? 44 8D 81 ? ? ? ? BA ? ? ? ? 48 8B 88 ? ? ? ? E8", "RowIndex"),
        ("48 83 EC 28 8D 41 ? 3D ? ? ? ? 77 20 48 8B 05 ? ? ? ? 44 8B C1 BA ? ? ? ? 48 8B 88 ? ? ? ? E8", "RowIndex"),
        ("48 83 EC 28 48 8B 05 ? ? ? ? BA ? ? ? ? 48 8B 88 ? ? ? ? E8", "SheetIndex"),
        ("48 8B 05 ? ? ? ? BA ? ? ? ? 48 8B 88 ? ? ? ? E9 ? ? ? ?", "RowCount"),
    ];

    public IReadOnlyList<ClientExcelGetter> FindExcelGetters(IReadOnlyDictionary<uint, string> sheets,
        CancellationToken token = default)
    {
        var getters = new HashSet<ClientExcelGetter>();
        foreach (var (pattern, suffix) in ExcelGetterPatterns)
        {
            int byteCount = pattern.Split(' ').Length;
            int endOpcodeOffset = suffix == "RowCount"
                ? byteCount - 5 : byteCount - 1;
            foreach (var match in FindBinaryPattern(pattern, true, int.MaxValue, token))
            {
                if (match.Rva is not uint start || !Map(start, true, out int offset, out int available) ||
                    available < endOpcodeOffset + 5) continue;
                var unwindRange = FindUnwind(start);
                if (unwindRange is { } range && (range.Start != start || range.End < start + endOpcodeOffset + 5))
                    continue;
                if (unwindRange is null && suffix != "RowCount") continue;
                var reader = new ByteArrayCodeReader(image, offset, endOpcodeOffset + 5);
                var decoder = Decoder.Create(64, reader);
                decoder.IP = start;
                uint? id = null;
                while (reader.CanReadByte)
                {
                    decoder.Decode(out var instruction);
                    if (instruction.IsInvalid) break;
                    if (instruction.Code == Code.Mov_r32_imm32 && instruction.Op0Register == Register.EDX)
                        id = instruction.Immediate32;
                    if (instruction.IP != (ulong)start + (uint)endOpcodeOffset) continue;
                    var flow = suffix == "RowCount" ? FlowControl.UnconditionalBranch : FlowControl.Call;
                    if (instruction.FlowControl == flow && NearTarget(instruction) is uint callee &&
                        IsExecutableRva(callee) && id is uint key && sheets.TryGetValue(key, out var sheet))
                        getters.Add(new(start, sheet, suffix, key));
                }
            }
        }
        return getters.GroupBy(entry => entry.Rva).Where(group => group.Count() == 1)
            .Select(group => group.First()).OrderBy(entry => entry.Rva).ToArray();
    }
}
