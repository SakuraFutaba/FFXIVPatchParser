using System.Globalization;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FFXIVPatchParser;

public sealed partial class LocalGameSource
{
    private sealed record DeveloperCommandCatalog(string ExecutableSha256, string[] GmSubcommands);

    public ResearchTable ReadCommandResearch(CancellationToken token = default)
    {
        var rows = new List<IReadOnlyList<string>>();
        int commandCount = 0;
        var parameters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var petNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (SheetNames.Contains("Pet") && ReadSheetPage("Pet", 0, 1, token).Columns.FirstOrDefault() is { Type: "String", Offset: 0 })
        {
            ReadSheetPage("Pet", 0, 1, (_, cells) =>
            {
                if (cells[0].Display.Length != 0) petNames.Add(cells[0].Display);
                return false;
            }, token);
        }
        var definitions = new SaintCoinachDefinitions();
        foreach (var name in new[] { "TextCommandParam", "TextCommand" })
        {
            var columns = ReadSheetPage(name, 0, 1, token).Columns;
            if (definitions.GetVerifiedBuiltIn(name, columns) is null)
                throw new NotSupportedException($"{name} 的 EXH 列布局尚未核对。");
            ReadSheetPage(name, 0, 1, (key, cells) =>
            {
                var id = key.RowId.ToString(CultureInfo.InvariantCulture);
                if (name == "TextCommandParam")
                {
                    if (cells[0].Display.Length != 0)
                    {
                        parameters.Add(cells[0].Display);
                    }
                }
                else
                {
                    string[] forms = [cells[8].Display, cells[5].Display, cells[9].Display, cells[6].Display];
                    var names = forms.Where(value => value.Length != 0).Distinct(StringComparer.Ordinal).ToArray();
                    if (names.Length == 0) return false;
                    var help = cells[7].Display;
                    rows.Add([names.Any(value => value.StartsWith("//", StringComparison.Ordinal)) ? "开发者指令" : "文本指令",
                        names[0], string.Join("、", names.Skip(1)), CommandUsage(help), help, name, id, DocumentedParameters(help, parameters, petNames)]);
                    commandCount++;
                }
                return false;
            }, token);
        }
        var executable = FindGameExecutable();
        int before = rows.Count;
        if (executable != null) AddCommandLiterals(executable, rows, token);
        var status = executable == null ? "未找到客户端程序" : $"客户端字面量 {rows.Count - before:N0} 条";
        return new ResearchTable([new("类别"), new("指令"), new("别名", true), new("用法与参数", true),
            new("完整帮助", true), new("来源"), new("行号 / RVA"), new("参数词条", true)], rows,
            $"{GameVersion} · 指令 {commandCount:N0} 条 · {status}");
    }

    private static string DocumentedParameters(string help, HashSet<string> parameters, HashSet<string> petNames)
    {
        var groups = new List<List<string>>();
        List<string>? terms = null;
        bool listsPetNames = false;
        foreach (var line in help.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith(">>", StringComparison.Ordinal))
            {
                var heading = line[2..].Trim();
                terms = null;
                if (heading.Length == 0 || heading.Contains("示例") || heading.Contains("范例")) continue;
                terms = [];
                groups.Add(terms);
                // 名称和投影外貌逐行列在帮助里，许多专名没有对应的 TextCommandParam 行。
                listsPetNames = heading is "召唤兽的名字" or "外貌";
                continue;
            }
            if (terms is null || line.Length == 0 || char.IsWhiteSpace(line[0]) || line is "无子命令" or "无参数") continue;
            if (listsPetNames && petNames.Contains(line))
            {
                if (!terms.Contains(line, StringComparer.OrdinalIgnoreCase)) terms.Add(line);
                continue;
            }
            var token = line.Split([' ', '　', '\t'], 2)[0];
            foreach (var form in token.Split(['(', ')', '（', '）', '/', '、'], StringSplitOptions.RemoveEmptyEntries))
                if (parameters.Contains(form) && !terms.Contains(form, StringComparer.OrdinalIgnoreCase))
                    terms.Add(form);
        }
        return string.Join("\n", groups.Where(group => group.Count > 0).Select(group => string.Join("、", group)));
    }

    private static string CommandUsage(string help)
    {
        var lines = help.ReplaceLineEndings("\n").Split('\n');
        var usage = new List<string>();
        if (lines[0].StartsWith('/')) usage.Add(lines[0]);
        bool parameters = false;
        foreach (var line in lines)
        {
            var value = line.Trim();
            if (value.StartsWith(">>", StringComparison.Ordinal))
                parameters = !value.Contains("示例") && !value.Contains("范例");
            if (parameters && value.Length != 0) usage.Add(line);
        }
        return string.Join("\n", usage);
    }

    private static void AddCommandLiterals(string path, List<IReadOnlyList<string>> rows, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        var gmTerms = ReadGmSubcommands(stream, token);
        using var pe = new PEReader(stream);
        foreach (var section in pe.PEHeaders.SectionHeaders.Where(s => s.Name == ".rdata"))
        {
            var data = pe.GetSectionData(section.VirtualAddress).GetContent().AsSpan();
            for (int index = 0; index < data.Length; index++)
            {
                if ((index & 65535) == 0) token.ThrowIfCancellationRequested();
                if (index > 0 && data[index - 1] != 0) continue;
                if (!data[index..].StartsWith("//"u8)) continue;
                int length = data[index..].IndexOf((byte)0);
                if (length <= 2 || length > 128) continue;
                if (!char.IsAsciiLetter((char)data[index + 2])) continue;
                int cursor = index + 3;
                while (cursor < index + length &&
                    (char.IsAsciiLetterOrDigit((char)data[cursor]) || data[cursor] == '_')) cursor++;
                if (cursor != index + length) continue;
                string literal = Encoding.ASCII.GetString(data.Slice(index, length));
                var terms = literal == "//gm" ? gmTerms : [];
                var help = terms.Length > 0
                    ? $"GM 指令入口。参数词条列出本构建客户端明确分派的 {terms.Length} 个一级子命令。"
                    : "客户端只读数据中的双斜线字符串，可用子命令待核对。";
                rows.Add(["开发者指令", literal, "", "", help, ".rdata", $"0x{section.VirtualAddress + index:X}",
                    string.Join("\n", terms.Chunk(6).Select(line => string.Join("、", line)))]);
            }
        }
    }

    private static string[] ReadGmSubcommands(Stream executable, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var resource = typeof(LocalGameSource).Assembly.GetManifestResourceStream(
            "FFXIVPatchParser.Definitions.DeveloperCommands.Cn758.json");
        if (resource is null || JsonSerializer.Deserialize<DeveloperCommandCatalog>(resource) is not { } catalog)
            return [];

        var hash = Convert.ToHexString(SHA256.HashData(executable));
        executable.Position = 0;
        return string.Equals(hash, catalog.ExecutableSha256, StringComparison.OrdinalIgnoreCase) ? catalog.GmSubcommands : [];
    }
}
