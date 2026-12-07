using Lumina.Data;
using Lumina.Data.Files.Excel;

namespace FFXIVPatchParser;

public sealed partial class LocalGameSource
{
    public static IReadOnlyList<SheetChange> CompareSheetFiles(ITableSource before, ITableSource after, CancellationToken token)
    {
        if (before is not LocalTableSource left || after is not LocalTableSource right)
            throw new ArgumentException("Benchmark 表格对照需要两个本地 SqPack。");
        var result = new List<SheetChange>();
        foreach (var name in before.Sheets.Keys.Union(after.Sheets.Keys).Order(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var oldExists = before.Sheets.ContainsKey(name);
            var newExists = after.Sheets.ContainsKey(name);
            if (!oldExists || !newExists)
            {
                result.Add(new(name, oldExists ? "removed" : "added"));
                continue;
            }
            var path = $"exd/{name}.exh";
            var oldHeader = left.Game.ReadBenchmarkHeader(path);
            var newHeader = right.Game.ReadBenchmarkHeader(path);
            if (!EqualBytes(oldHeader?.Data, newHeader?.Data) ||
                (oldHeader != null && newHeader != null && PagesDiffer(oldHeader)))
                result.Add(new(name, "modified"));

            bool PagesDiffer(ExcelHeaderFile header)
            {
                var suffix = header.Languages.Contains(Language.ChineseSimplified) ? "_chs" : "";
                foreach (var page in header.DataPages)
                {
                    token.ThrowIfCancellationRequested();
                    var pagePath = $"exd/{name}_{page.StartId}{suffix}.exd";
                    if (!EqualBytes(left.Game.ReadBenchmarkPage(pagePath), right.Game.ReadBenchmarkPage(pagePath))) return true;
                }
                return false;
            }
        }
        return result;
    }

    private static bool EqualBytes(byte[]? left, byte[]? right) =>
        left == null ? right == null : right != null && left.AsSpan().SequenceEqual(right);

    private ExcelHeaderFile? ReadBenchmarkHeader(string path)
    {
        lock (gate) return game.GetFile<ExcelHeaderFile>(path);
    }

    private byte[]? ReadBenchmarkPage(string path)
    {
        lock (gate) return game.GetFile(path)?.Data;
    }
}
