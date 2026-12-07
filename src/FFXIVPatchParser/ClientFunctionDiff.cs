namespace FFXIVPatchParser;

public sealed record ClientFunctionPair(string Name, uint? BeforeRva, uint? AfterRva, string Source);
public sealed record ClientFunctionDiffLine(string Change, ClientFunctionInstruction? Before, ClientFunctionInstruction? After);

public static class ClientFunctionDiff
{
    public static IReadOnlyList<ClientFunctionPair> Match(ClientFunctionIndex before, ClientFunctionIndex after,
        CancellationToken token = default)
    {
        var left = Names(before);
        var right = Names(after);
        var matches = new List<ClientFunctionPair>();
        foreach (var name in left.Keys.Union(right.Keys, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            left.TryGetValue(name, out var a);
            right.TryGetValue(name, out var b);
            matches.Add(new(name, a?.Rva, b?.Rva, (a ?? b)!.Source));
        }
        return matches.OrderBy(pair => pair.Name, StringComparer.Ordinal).ToArray();
    }

    private sealed record Location(uint Rva, string Source);

    private static Dictionary<string, Location> Names(ClientFunctionIndex index)
    {
        var names = new Dictionary<string, Location>(StringComparer.Ordinal);
        foreach (var signature in index.Signatures)
            if (signature.Kind == "Function" && signature.Status == "Resolved" && signature.TargetRva is uint target)
                names[signature.Name] = new(target, "FFCS 签名");
        foreach (var function in index.Functions)
            names.TryAdd(function.Name, new(function.Rva, "项目人工核对"));
        foreach (var symbol in index.TransferredSymbols)
            if (symbol.Kind == "Function" && symbol.TargetRva is uint rva && index.IsExecutableRva(rva))
                names.TryAdd(symbol.Name, new(rva, symbol.Origin));
        return names;
    }

    public static IReadOnlyList<ClientFunctionDiffLine> Compare(ClientFunctionIndex before, ClientFunctionIndex after,
        ClientFunctionPair pair, CancellationToken token = default) =>
        Compare(before, after, pair, pair.BeforeRva is uint left ? before.DisassembleManual(left, token) : null,
            pair.AfterRva is uint right ? after.DisassembleManual(right, token) : null, token);

    public static IReadOnlyList<ClientFunctionDiffLine> Compare(ClientFunctionIndex before, ClientFunctionIndex after,
        ClientFunctionPair pair, ClientFunctionAnalysis? beforeFunction, ClientFunctionAnalysis? afterFunction, CancellationToken token)
    {
        var left = Read(before, pair.BeforeRva, beforeFunction, token);
        var right = Read(after, pair.AfterRva, afterFunction, token);
        if (pair.BeforeRva == null) return right.Select(line => new ClientFunctionDiffLine("仅新版", null, line.Row)).ToArray();
        if (pair.AfterRva == null) return left.Select(line => new ClientFunctionDiffLine("仅旧版", line.Row, null)).ToArray();
        var result = new List<ClientFunctionDiffLine>();
        int i = 0, j = 0;
        while (i < left.Length && j < right.Length)
        {
            token.ThrowIfCancellationRequested();
            if (left[i].Key == right[j].Key)
            {
                result.Add(new(left[i].Row.Bytes == right[j].Row.Bytes ? "相同" : "重定位", left[i++].Row, right[j++].Row));
                continue;
            }
            // 限制向前查找的窗口，大函数也可以逐行对齐，无需分配二次方大小的矩阵。
            const int window = 48;
            var skipLeft = Find(left, i, right[j].Key, window);
            var skipRight = Find(right, j, left[i].Key, window);
            if (skipRight > 0 && (skipLeft < 0 || skipRight < skipLeft))
                for (int n = 0; n < skipRight; n++) result.Add(new("新增", null, right[j++].Row));
            else if (skipLeft > 0)
                for (int n = 0; n < skipLeft; n++) result.Add(new("移除", left[i++].Row, null));
            else
                result.Add(new("修改", left[i++].Row, right[j++].Row));
        }
        while (i < left.Length) result.Add(new("移除", left[i++].Row, null));
        while (j < right.Length) result.Add(new("新增", null, right[j++].Row));
        return result;
    }

    private sealed record Line(ClientFunctionInstruction Row, string Key);

    private static int Find(Line[] lines, int position, string key, int window)
    {
        for (int offset = 1; offset <= window && position + offset < lines.Length; offset++)
            if (lines[position + offset].Key == key) return offset;
        return -1;
    }

    private static Line[] Read(ClientFunctionIndex index, uint? entry, ClientFunctionAnalysis? function, CancellationToken token)
    {
        if (entry is not uint start || function == null) return [];
        var instructions = function.Instructions;
        var local = instructions.Select(row => row.Rva).ToHashSet();
        var result = new Line[instructions.Count];
        for (int i = 0; i < result.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = instructions[i];
            var tokens = index.FormatInstruction(row, hexadecimal: true,
                resolveName: rva => local.Contains(rva) ? $"local({(long)rva - start})" : null);
            result[i] = new(row, string.Concat(tokens.Select(t => t.Text)));
        }
        return result;
    }
}
