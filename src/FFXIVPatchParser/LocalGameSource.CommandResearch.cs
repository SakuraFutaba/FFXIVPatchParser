using System.Globalization;
using System.Reflection.PortableExecutable;
using System.Text;

namespace FFXIVPatchParser;

public sealed partial class LocalGameSource
{
    public ResearchTable ReadCommandResearch(CancellationToken token = default)
    {
        var rows = new List<IReadOnlyList<string>>();
        int commandCount = 0, parameterCount = 0;
        var definitions = new SaintCoinachDefinitions();
        foreach (var name in new[] { "TextCommand", "TextCommandParam" })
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
                        rows.Add(["参数词条", cells[0].Display, "", "", "", name, id]);
                        parameterCount++;
                    }
                }
                else
                {
                    string[] forms = [cells[8].Display, cells[5].Display, cells[9].Display, cells[6].Display];
                    var names = forms.Where(value => value.Length != 0).Distinct(StringComparer.Ordinal).ToArray();
                    if (names.Length == 0) return false;
                    var help = cells[7].Display;
                    rows.Add([names.Any(value => value.StartsWith("//", StringComparison.Ordinal)) ? "双斜线指令" : "文本指令",
                        names[0], string.Join("、", names.Skip(1)), CommandUsage(help), help, name, id]);
                    commandCount++;
                }
                return false;
            }, token);
        }
        var executable = FindGameExecutable();
        int before = rows.Count;
        if (executable != null) AddCommandLiterals(executable, rows, token);
        var status = executable == null ? "未找到客户端程序" : $"客户端字面量 {rows.Count - before:N0} 条";
        return new ResearchTable([new("类别"), new("指令 / 词条"), new("别名", true), new("用法与参数", true),
            new("完整帮助", true), new("来源"), new("行号 / RVA")], rows,
            $"{GameVersion} · 指令 {commandCount:N0} 条 · 独立参数词条 {parameterCount:N0} 条 · {status}");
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
        using var pe = new PEReader(stream);
        foreach (var section in pe.PEHeaders.SectionHeaders.Where(s => s.Name == ".rdata"))
        {
            var data = pe.GetSectionData(section.VirtualAddress).GetContent().AsSpan();
            for (int index = 0; index < data.Length; index++)
            {
                if ((index & 65535) == 0) token.ThrowIfCancellationRequested();
                if (index > 0 && data[index - 1] != 0) continue;
                bool doubleSlash = data[index..].StartsWith("//"u8);
                bool petSetting = data[index..].StartsWith("SolBahamutSize\0"u8);
                if (!doubleSlash && !petSetting) continue;
                int length = data[index..].IndexOf((byte)0);
                if (length <= 2 || length > 128) continue;
                if (doubleSlash)
                {
                    if (!char.IsAsciiLetter((char)data[index + 2])) continue;
                    int cursor = index + 3;
                    while (cursor < index + length &&
                        (char.IsAsciiLetterOrDigit((char)data[cursor]) || data[cursor] == '_')) cursor++;
                    if (cursor != index + length) continue;
                }
                string literal = Encoding.ASCII.GetString(data.Slice(index, length));
                rows.Add([petSetting ? "设置键线索" : "双斜线字面量", literal, "", "",
                    petSetting ? "召唤兽尺寸设置键。对应的公开指令见 /petsize。" : "客户端只读数据中的独立字符串，是否注册为指令待核对。",
                    ".rdata", $"0x{section.VirtualAddress + index:X}"]);
            }
        }
    }
}
