namespace FFXIVPatchParser.Desktop;

public partial class ExeFunctionResearchView
{
    internal QuickSearch QuickFunctions()
    {
        var directory = functions;
        var signatures = index?.Signatures ?? [];
        var aliases = localNames;
        return (query, token) => FindMatches(query, token);

        IEnumerable<QuickMatch> FindMatches(string query, CancellationToken token)
        {
            if (query.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && TryParseRva(query, out var address))
            {
                var data = signatures.FirstOrDefault(result => result.Status == "Resolved" &&
                    result.Kind != "Function" && result.TargetRva == address);
                yield return data == null
                    ? new QuickMatch("跳转到 RVA", Hex(address), () => Open(address))
                    : new QuickMatch(data.Name, Hex(address), () => OpenSignatureResult(data));
            }

            var emitted = new HashSet<(string Name, uint Rva)>();
            if (query.Length != 0)
            {
                foreach (var (namedRva, alias) in aliases)
                {
                    token.ThrowIfCancellationRequested();
                    if (WorkspaceQuickSources.Matches(alias, query) && emitted.Add((alias, namedRva)))
                        yield return new QuickMatch(alias, Hex(namedRva), () => OpenNamedAddress(namedRva));
                }
                foreach (var symbol in signatures)
                {
                    token.ThrowIfCancellationRequested();
                    if (symbol is not { Status: "Resolved", TargetRva: { } target } ||
                        !WorkspaceQuickSources.Matches(symbol.Name, query) || !emitted.Add((symbol.Name, target))) continue;
                    yield return symbol.Kind == "Function" ? new QuickMatch(symbol.Name, Hex(target), () => Open(target)) :
                        new QuickMatch(symbol.Name, Hex(target), () => OpenSignatureResult(symbol));
                }
            }

            // 输入名称时也列出无符号的入口。空查询优先展示已核对的函数。
            var entries = query.Length == 0 ? directory.Where(choice => choice.Entry != null) : directory;
            foreach (var choice in entries)
            {
                token.ThrowIfCancellationRequested();
                if ((WorkspaceQuickSources.Matches(choice.Name, query) ||
                    WorkspaceQuickSources.Matches(choice.Directory.Name, query) ||
                    WorkspaceQuickSources.Matches(choice.Entry?.Title ?? "", query)) && emitted.Add((choice.Name, choice.Rva)))
                    yield return new QuickMatch(choice.Name, choice.Address, () => Open(choice.Rva));
            }
        }

        void Open(uint rva)
        {
            FunctionChosen?.Invoke();
            OpenAtRva(rva);
        }

        void OpenNamedAddress(uint rva)
        {
            if (index is not { } current) return;
            if (current.IsExecutableRva(rva)) Open(rva);
            else if (current.TryMapRvaToFileOffset(rva, out long offset)) RequestBytes(rva, offset);
            else
            {
                var signature = current.Signatures.FirstOrDefault(result => result.TargetRva == rva);
                if (signature != null) OpenSignatureResult(signature);
            }
        }
    }
}
