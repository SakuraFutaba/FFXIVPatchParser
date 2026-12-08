using System.Collections.Frozen;
using System.IO.Compression;
using System.Text.Json;

namespace FFXIVPatchParser;

public enum ClientStructKind { Struct, Union, Enum }
public enum ClientStructMethodKind { Member, Virtual, Static, StaticAddress }

public static class ClientStructCatalog
{
    private const string Resource = "FFXIVPatchParser.Definitions.ClientStructs.6ca4097df6c3934749ff6f143f780a4ca23eb545.json.gz";
    private sealed record LayoutSource(string Commit, string Repository, string SourcePath, string Sha256, ClientStructDefinition[] Types);
    private sealed record Catalog(LayoutSource Source, IReadOnlyList<ClientStructDefinition> Types,
        FrozenDictionary<string, ClientStructDefinition> Qualified, FrozenDictionary<string, ClientStructDefinition> Unambiguous);
    private static readonly string[] Prefixes = ["const ", "volatile ", "struct ", "union ", "enum class ", "enum ", "class "];
    private static readonly Lazy<Catalog> State = new(Load);

    public static IReadOnlyList<ClientStructDefinition> Types => State.Value.Types;
    public static string SourceCommit => State.Value.Source.Commit;
    public static string SourceSha256 => State.Value.Source.Sha256;
    public static string SourceUrl => $"{State.Value.Source.Repository}/blob/{SourceCommit}/{State.Value.Source.SourcePath}";

    public static ClientStructDefinition? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var catalog = State.Value;
        string key = Key(name);
        return catalog.Qualified.GetValueOrDefault(key) ?? catalog.Unambiguous.GetValueOrDefault(key);
    }

    public static bool TryGet(string? name, out ClientStructDefinition? definition) => (definition = Find(name)) != null;

    private static Catalog Load()
    {
        using var file = typeof(ClientStructCatalog).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidDataException("类型布局资源不存在。");
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var source = JsonSerializer.Deserialize<LayoutSource>(gzip)
            ?? throw new InvalidDataException("无法读取 FFCS 类型布局。");
        var types = source.Types.OrderBy(type => type.QualifiedName, StringComparer.OrdinalIgnoreCase).ToArray();
        var names = types.ToFrozenDictionary(type => Key(type.QualifiedName), StringComparer.OrdinalIgnoreCase);
        var shortNames = types.GroupBy(type => Key(type.Name), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToFrozenDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        return new(source, Array.AsReadOnly(types), names, shortNames);
    }

    private static string Key(string value)
    {
        value = value.Trim();
        while (true)
        {
            string? prefix = Array.Find(Prefixes, prefix => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (prefix == null) break;
            value = value[prefix.Length..].TrimStart();
        }
        value = value.Replace("::", ".", StringComparison.Ordinal);
        while (value.EndsWith('*') || value.EndsWith('&')) value = value[..^1].TrimEnd();
        if (value.StartsWith("global.", StringComparison.OrdinalIgnoreCase)) value = value["global.".Length..];
        if (value.StartsWith("FFXIVClientStructs.", StringComparison.OrdinalIgnoreCase)) value = value["FFXIVClientStructs.".Length..];
        if (value.StartsWith("FFXIV.", StringComparison.OrdinalIgnoreCase)) value = value["FFXIV.".Length..];
        return value.Contains(' ') && value.Contains('<') ? value.Replace(", ", ",", StringComparison.Ordinal) : value;
    }
}

public sealed partial class ClientStructDefinition
{
    public string Name { get; init; } = "";
    public string QualifiedName { get; init; } = "";
    public ClientStructKind Kind { get; init; }
    public int? Size { get; init; }
    public string? UnderlyingType { get; init; }
    public bool IsFlags { get; init; }
    public bool IsPacked { get; init; }
    public int? VtableSize { get; init; }
    public string? Description { get; init; }
    public string? SourcePath { get; init; }
    public int? SourceLine { get; init; }
    public IReadOnlyList<ClientStructField> Fields { get; init; } = [];
    public IReadOnlyList<ClientStructEnumValue> Values { get; init; } = [];
    public IReadOnlyList<ClientStructMethod> Methods { get; init; } = [];
}

public sealed class ClientStructField
{
    public int? ExcelColumn { get; init; }
    public string Name { get; init; } = "";
    public string Type { get; init; } = "";
    public int Offset { get; init; }
    public int? Count { get; init; }
    public int? Size { get; init; }
    public bool IsBase { get; init; }
    public bool IsString { get; init; }
    public string? ReturnType { get; init; }
    public string? Description { get; init; }
    public string? SourcePath { get; init; }
    public int? SourceLine { get; init; }
    public IReadOnlyList<ClientStructParameter> Parameters { get; init; } = [];
    public IReadOnlyList<ClientStructField> Bits { get; init; } = [];
}

public sealed class ClientStructEnumValue
{
    public string Name { get; init; } = "";
    public string Value { get; init; } = "";
    public string? Description { get; init; }
    public string? SourcePath { get; init; }
    public int? SourceLine { get; init; }
}

public sealed class ClientStructMethod
{
    public string Name { get; init; } = "";
    public string? ReturnType { get; init; }
    public ClientStructMethodKind Kind { get; init; }
    public int? VtableOffset { get; init; }
    public string? Signature { get; init; }
    public bool IsPointer { get; init; }
    public IReadOnlyList<int> RelativeFollowOffsets { get; init; } = [];
    public string? Description { get; init; }
    public string? SourcePath { get; init; }
    public int? SourceLine { get; init; }
    public IReadOnlyList<ClientStructParameter> Parameters { get; init; } = [];
}

public sealed record ClientStructParameter(string Name, string Type);
