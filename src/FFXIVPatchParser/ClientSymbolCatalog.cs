using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FFXIVPatchParser;

public sealed record ClientSymbolSourceEntry(string Name, string Kind, uint Rva, int? Slot = null);
public sealed record ClientSymbolSource(string Build, string Commit, ClientSymbolSourceEntry[] Entries);
public sealed record ClientSymbolPattern(string Pattern, int? RelativeOffset = null, int NextOffset = 0);
public sealed record ClientSymbolCrossReference(uint SiteRva, uint FunctionRva, string Kind);
public sealed record ClientSymbolVirtualSlot(int Index, uint FunctionRva);
public sealed record ClientSymbolLocation(uint Rva, int FunctionLength, ClientSymbolPattern[] Patterns,
    ClientSymbolCrossReference[] References)
{
    public ulong? FunctionFingerprint { get; init; }
    public ClientSymbolVirtualSlot[]? VirtualSlots { get; init; }
}

public sealed record ClientTransferredSymbol(string Name, string Kind, uint SourceRva, uint? TargetRva, string Evidence,
    IReadOnlyList<uint> Candidates)
{
    public string Origin { get; init; } = "data.yml";
    [JsonIgnore] public string Status => TargetRva.HasValue ? "Resolved" : "NeedsReview";
}

public sealed record ClientSymbolCatalog(string Build, string Sha256, string SourceBuild, string SourceCommit,
    string SourceSha256, ClientTransferredSymbol[] Symbols, ClientSymbolLocation[] Locations)
{
    public uint? TimeDateStamp { get; init; }
    public ClientTransferredSymbol[] SupplementalSymbols { get; init; } = [];
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static ClientSymbolCatalog Read(string path)
    {
        using var input = File.OpenRead(path);
        if (!path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) return Read(input);
        using var decoded = new GZipStream(input, CompressionMode.Decompress);
        return Read(decoded);
    }

    internal static ClientSymbolCatalog Read(Stream input) => JsonSerializer.Deserialize<ClientSymbolCatalog>(input, JsonOptions)
        ?? throw new InvalidDataException("符号目录为空。");

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = File.Create(pending))
            {
                if (path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
                {
                    using var encoded = new GZipStream(output, CompressionLevel.SmallestSize);
                    JsonSerializer.Serialize(encoded, this, JsonOptions);
                }
                else JsonSerializer.Serialize(output, this, JsonOptions);
            }
            File.Move(pending, path, overwrite: true);
        }
        finally { File.Delete(pending); }
    }
}
