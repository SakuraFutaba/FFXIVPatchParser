using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;

namespace FFXIVPatchParser;

public sealed partial class ClientFunctionIndex
{
    private sealed record DecompiledCatalog(string Sha256, Dictionary<uint, ClientDecompiledLine[]> Functions);
    private static readonly ConcurrentDictionary<string, Lazy<DecompiledCatalog?>> DecompiledCatalogs = new(StringComparer.Ordinal);

    private ClientDecompiledLine[]? ReadPrecomputedDecompilation(uint rva)
    {
        var catalog = DecompiledCatalogs.GetOrAdd(Sha256, hash => new(() => LoadDecompiledCatalog(hash))).Value;
        return catalog?.Functions.GetValueOrDefault(rva);
    }

    private static DecompiledCatalog? LoadDecompiledCatalog(string hash)
    {
        var assembly = typeof(ClientFunctionIndex).Assembly;
        using var stream = assembly.GetManifestResourceStream($"FFXIVPatchParser.Definitions.ClientDecompiled.{hash}.json.gz");
        if (stream == null) return null;
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        var catalog = JsonSerializer.Deserialize<DecompiledCatalog>(gzip);
        return catalog?.Sha256 == hash ? catalog : null;
    }
}
