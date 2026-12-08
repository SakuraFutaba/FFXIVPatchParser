using System.Globalization;
using Lumina.Data.Files.Excel;
using Lumina.Data.Structs.Excel;

namespace FFXIVPatchParser;

public sealed partial class LocalGameSource
{
    private readonly object excelStructGate = new();
    private volatile IReadOnlyList<ClientStructDefinition>? excelStructs;

    public ClientStructDefinition? ReadExcelStruct(string sheetName, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(sheetName)) return null;
        if (excelStructs is { } catalog)
        {
            string sourcePath = $"exd/{sheetName}.exh";
            return catalog.FirstOrDefault(s => string.Equals(s.SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase));
        }
        string? sheet = SheetNames.FirstOrDefault(s => string.Equals(s, sheetName, StringComparison.OrdinalIgnoreCase));
        if (sheet is null) return null;
        return ReadExcelStructHeader(sheet, ExcelIdentifier(sheet), new SaintCoinachDefinitions(), out _);
    }

    private ClientStructDefinition? ReadExcelStructHeader(string sheet, string name,
        SaintCoinachDefinitions definitions, out string? failure)
    {
        failure = null;
        try
        {
            ExcelHeaderFile? header;
            lock (gate) header = game.GetFile<ExcelHeaderFile>($"exd/{sheet}.exh");
            if (header is null)
            {
                failure = "未找到 EXH 文件。";
                return null;
            }
            var columns = header.ColumnDefinitions.Select((c, i) => new SheetColumn(
                i.ToString(CultureInfo.InvariantCulture), $"Column{i}", c.Type.ToString(), c.Offset)).ToArray();
            var schema = definitions.GetVerifiedBuiltIn(sheet, columns);
            string label = "Local · " + GameVersion + " · " + SqPackPath;
            if (sheet.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && definitions.IsBound(sheet, label, columns))
                schema = definitions.Get(sheet) ?? schema;
            return CreateExcelStruct(sheet, name, header, schema);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            failure = ex is InvalidDataException ? ex.Message : "EXH 文件损坏，无法读取列布局。";
            return null;
        }
    }

    public IReadOnlyList<ClientStructDefinition> ReadExcelStructs(CancellationToken token = default)
    {
        lock (excelStructGate)
        {
            token.ThrowIfCancellationRequested();
            if (excelStructs is not null) return excelStructs;
            var result = new List<ClientStructDefinition>(SheetNames.Count);
            var definitions = new SaintCoinachDefinitions();
            byte[]? directory;
            lock (gate) directory = game.GetFile("exd/root.exl")?.Data;
            var ids = ReadExcelSheetIds(directory ?? throw new FileNotFoundException("缺少 exd/root.exl。"));
            var entries = new List<ClientStructEnumValue>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sheet in SheetNames.Union(ids.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                string name = ExcelIdentifier(sheet);
                while (!names.Add(name)) name += "_";
                var definition = ReadExcelStructHeader(sheet, name, definitions, out var failure);
                if (definition is not null) result.Add(definition);
                if (ids.TryGetValue(sheet, out int sheetId))
                    entries.Add(new() { Name = name, Value = sheetId.ToString(CultureInfo.InvariantCulture), Description = sheet + " 表号。" + failure });
            }
            result.Add(new() { Name = "SheetsEnum", QualifiedName = "Component::Exd::SheetsEnum",
                Kind = ClientStructKind.Enum, UnderlyingType = "uint32_t", Size = 4, SourcePath = "exd/root.exl",
                Values = entries, Description = "当前客户端的 EXD 表编号，用于根据表号定位数据表。" });
            return excelStructs = result.AsReadOnly();
        }
    }

    private static Dictionary<string, int> ReadExcelSheetIds(byte[] data)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        using var input = new StringReader(System.Text.Encoding.UTF8.GetString(data));
        input.ReadLine();
        while (input.ReadLine() is { } line)
        {
            int comma = line.LastIndexOf(',');
            if (comma > 0 && int.TryParse(line.AsSpan(comma + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && id >= 0)
                result[line[..comma]] = id;
        }
        return result;
    }

    private static ClientStructDefinition CreateExcelStruct(string sheet, string name, ExcelHeaderFile header, SheetDefinition? schema)
    {
        var fields = new List<ClientStructField>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var columns = header.ColumnDefinitions.Select((column, index) => (column, index));
        int cursor = 0;
        void AddGap(int end)
        {
            if (end <= cursor) return;
            fields.Add(new() { Name = $"_gap{cursor:X}", Type = "std::byte", Count = end - cursor, Size = end - cursor,
                Offset = cursor, Description = "固定行中未被列定义覆盖的字节。" });
        }
        foreach (var group in columns.GroupBy(item => item.column.Offset).OrderBy(group => group.Key))
        {
            int offset = group.Key;
            if (offset < cursor) throw new InvalidDataException($"{sheet} 的 EXH 物理列范围重叠。");
            AddGap(offset);
            var first = group.First();
            if (group.All(item => (int)item.column.Type is >= 0x19 and <= 0x20))
            {
                var bits = group.OrderBy(item => item.column.Type).Select(item => new ClientStructField
                {
                    ExcelColumn = item.index, Name = FieldName(item.index), Type = "bool", Offset = (int)item.column.Type - 0x19,
                    Description = $"第 {item.index} 列。"
                }).ToArray();
                fields.Add(new() { Name = $"Flags{offset:X2}", Type = "uint8_t", Offset = offset, Size = 1,
                    Description = "同一字节内的开关，按下列位掩码读取。", Bits = bits });
                cursor = offset + 1;
                continue;
            }
            if (group.Count() != 1) throw new InvalidDataException($"{sheet} 的多个非位列使用同一偏移 0x{offset:X}。");
            var (type, size) = (int)first.column.Type switch
            {
                0 => ("uint32_t", 4), 1 => ("bool", 1), 2 => ("int8_t", 1), 3 => ("uint8_t", 1),
                4 => ("int16_t", 2), 5 => ("uint16_t", 2), 6 => ("int32_t", 4), 7 => ("uint32_t", 4),
                9 => ("float", 4), 10 => ("int64_t", 8), 11 => ("uint64_t", 8), _ => ("std::byte", 1)
            };
            string description = $"第 {first.index} 列，EXH 类型 {first.column.Type}。";
            if ((int)first.column.Type == 0) description += " 相对于本行可变数据区的字符串偏移。";
            if (schema?.Fields.GetValueOrDefault(first.index)?.Converter is { } converter &&
                converter.TryGetProperty("target", out var target)) description += $" 关联表 {target}。";
            fields.Add(new() { ExcelColumn = first.index, Name = FieldName(first.index), Type = type, Offset = offset, Size = size, Description = description });
            cursor = offset + size;
        }
        if (cursor > header.Header.DataOffset) throw new InvalidDataException($"{sheet} 的列超出 EXH 固定行长度。");
        AddGap(header.Header.DataOffset);
        bool subrow = header.Header.Variant == ExcelVariant.Subrows;
        return new() { Name = name, QualifiedName = $"Component::Exd::Sheets::{name}", IsPacked = true,
            Size = header.Header.DataOffset, SourcePath = $"exd/{sheet}.exh", Fields = fields,
            Description = $"{sheet} 表的{(subrow ? "子行" : "数据行")}固定区布局。列号从 0 开始。"
                + (subrow ? " 子行编号位于固定区起点前两个字节。" : "")
                + (schema is null ? " 字段按当前 EXH 列号标识。" : " 具名字段来自与当前 EXH 匹配的字段定义。") };

        string FieldName(int index)
        {
            string? semantic = schema?.Fields.GetValueOrDefault(index)?.Name;
            string member = string.IsNullOrWhiteSpace(semantic) ? $"Column{index}" : ExcelIdentifier(semantic);
            while (!names.Add(member)) member += $"_{index}";
            return member;
        }
    }

    private static string ExcelIdentifier(string value)
    {
        var chars = value.Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_').ToArray();
        string name = new string(chars).TrimEnd('_');
        if (name.Length == 0 || char.IsAsciiDigit(name[0])) name = "_" + name;
        return name;
    }
}
