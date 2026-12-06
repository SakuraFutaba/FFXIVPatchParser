using System.IO.Compression;

namespace FFXIVPatchParser;

public sealed partial class ClientFunctionIndex
{
    private const string EmbeddedSymbolCatalogPrefix = "FFXIVPatchParser.Definitions.ClientSymbols.";
    private const string InitialCatalogHash = "15A24E8E26491B0CD0CB210897B8CC3540B786CF9D982E4102F6681FEFDB3FB4";
    private static readonly Lazy<ClientSymbolCatalog?> InitialCatalog = new(() => ReadEmbeddedCatalog(InitialCatalogHash));
    private readonly Dictionary<uint, string> transferredFunctionSources = [];
    private ILookup<uint, ClientTransferredSymbol>? catalogNames;
    private Dictionary<uint, ClientSymbolLocation>? symbolLocations;
    public IReadOnlyList<ClientTransferredSymbol> TransferredSymbols { get; private set; } = [];
    public ClientSymbolLocation? FindSymbolLocation(uint rva) => symbolLocations?.GetValueOrDefault(rva);
    public IEnumerable<ClientTransferredSymbol> FindTransferredSymbols(uint rva) => catalogNames?[rva] ?? [];

    private static ClientSymbolCatalog? ReadEmbeddedCatalog(string hash)
    {
        var assembly = typeof(ClientFunctionIndex).Assembly;
        using var stream = assembly.GetManifestResourceStream(EmbeddedSymbolCatalogPrefix + hash + ".json.gz");
        if (stream == null) return null;
        using var decoded = new GZipStream(stream, CompressionMode.Decompress);
        return ClientSymbolCatalog.Read(decoded);
    }

    private static string SymbolCachePath(string hash) => Path.Combine(Workspace.Temp, "client-symbols", hash + ".json.gz");
    private static ClientSymbolCatalog? ReadLocalCatalog(string hash)
    {
        string compressed = SymbolCachePath(hash);
        string plain = Path.ChangeExtension(compressed, null);
        string? file = File.Exists(plain) ? plain : File.Exists(compressed) ? compressed : null;
        return file == null ? null : ClientSymbolCatalog.Read(file);
    }

    private ClientSymbolCatalog? ReadExactSymbolCatalog() => ReadLocalCatalog(Sha256) ??
        (Sha256 == InitialCatalogHash ? InitialCatalog.Value : ReadEmbeddedCatalog(Sha256));

    private void ApplySymbolCatalog(ClientSymbolCatalog? catalog, CancellationToken token)
    {
        if (catalog == null || !catalog.Sha256.Equals(Sha256, StringComparison.OrdinalIgnoreCase)) return;
        var independent = Signatures.Select(row => (row.Name, row.TargetRva))
            .Concat(Functions.Select(row => (row.Name, (uint?)row.Rva))).ToHashSet();
        TransferredSymbols = catalog.Symbols.Concat(catalog.SupplementalSymbols.Where(item =>
            !independent.Contains((item.Name, item.TargetRva)))).ToArray();
        symbolLocations = catalog.Locations.ToDictionary(location => location.Rva);
        catalogNames = TransferredSymbols.Where(symbol => symbol.TargetRva.HasValue).ToLookup(symbol => symbol.TargetRva!.Value);
        var leaves = signatureLeaves.ToList();
        foreach (var group in catalogNames)
        {
            token.ThrowIfCancellationRequested();
            uint rva = group.Key;
            var ordered = group.OrderBy(item => item.Origin == "FFCS 签名" ? 0 : 1).ToArray();
            var symbol = ordered[0];
            string[] previous = signatureNames.GetValueOrDefault(rva) ?? [];
            signatureNames[rva] = previous.Concat(ordered.Select(item => item.Name)).Distinct(StringComparer.Ordinal).ToArray();
            signatureSymbolKinds.TryAdd(rva, symbol.Kind switch
            {
                "Function" => ClientInstructionTokenKind.FunctionSymbol,
                "VirtualTable" => ClientInstructionTokenKind.VirtualTableSymbol,
                "Instance" => ClientInstructionTokenKind.InstanceSymbol,
                _ => ClientInstructionTokenKind.StaticSymbol
            });
            var function = ordered.FirstOrDefault(item => item.Kind == "Function");
            if (function == null || !Map(rva, true, out int offset, out int available)) continue;
            bool hasSignature = signatureFunctions.ContainsKey(rva);
            var origins = group.Where(item => item.Kind == "Function").Select(item => item.Origin);
            if (hasSignature) origins = origins.Prepend("FFCS 签名");
            transferredFunctionSources.Add(rva, string.Join(" · ", origins.Distinct(StringComparer.Ordinal)));
            if (hasSignature) continue;
            var range = FindUnwind(rva);
            int length = Math.Clamp(symbolLocations.GetValueOrDefault(rva)?.FunctionLength ?? 0, 0, available);
            uint end = range is { } actual && actual.Start == rva ? PrimaryRangeEnd(actual) :
                length > 0 ? rva + (uint)length : ManualRangeEnd(rva, available);
            var entry = new ClientFunctionEntry(function.Name, function.Name, function.Origin, rva, end, offset, function.Evidence, [], []);
            signatureFunctions.Add(rva, entry);
            if (range == null) leaves.Add(entry);
        }
        signatureLeaves = leaves.OrderBy(entry => entry.Rva).ToArray();
    }

    private bool RepairInstalledSymbolCatalog(string? connectedBuild, bool compareToBaseline, CancellationToken token)
    {
        if (TransferredSymbols.Count > 0 ||
            !compareToBaseline && (connectedBuild == null || string.CompareOrdinal(connectedBuild, "2026.11.25.0000.0000") <= 0) ||
            InitialCatalog.Value is not { TimeDateStamp: uint baselineTime } baseline || TimeDateStamp <= baselineTime) return false;
        var repaired = RepairSymbols(baseline, token);
        token.ThrowIfCancellationRequested();
        // 没有足够稳定锚点的 EXE 不写入本地目录，仍可使用独立 FFCS 签名。
        int supported = repaired.Symbols.Count(symbol => symbol.TargetRva.HasValue);
        if (supported < 100 || supported * 4 < baseline.Symbols.Count(symbol => symbol.TargetRva.HasValue)) return false;
        try { repaired.Save(SymbolCachePath(Sha256)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        ApplySymbolCatalog(repaired, token);
        cachedListing = null;
        return true;
    }
}
