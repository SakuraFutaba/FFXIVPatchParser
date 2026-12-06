using System.IO.Compression;
using System.Text.Json;

namespace FFXIVPatchParser;

public sealed partial class ClientFunctionIndex
{
    private sealed record VirtualTableMember(string Name, string? Prototype = null);
    private sealed record VirtualTableType(Dictionary<int, VirtualTableMember> Slots, string? PrimaryBase, int? SlotCount,
        Dictionary<string, int>? SecondaryCounts);
    private sealed record VirtualTableTypes(string Build, Dictionary<string, VirtualTableType> Types)
    {
        public VirtualTableType? Find(string name) => Types.GetValueOrDefault(NormalizeSymbolName(name));

        public VirtualTableMember? FindMember(string name, int slot)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (string? type = name; type != null && seen.Add(type);)
            {
                var current = Find(type);
                if (current?.Slots.GetValueOrDefault(slot) is { } item) return item;
                type = current?.PrimaryBase;
            }
            return null;
        }
    }

    private static readonly Lazy<VirtualTableTypes?> DeclaredVirtualTableTypes = new(() =>
    {
        using var source = typeof(ClientFunctionIndex).Assembly.GetManifestResourceStream(
            "FFXIVPatchParser.Definitions.ClientVtables.Ffcs.json.gz");
        if (source == null) return null;
        using var data = new GZipStream(source, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<VirtualTableTypes>(data, ClientSymbolCatalog.JsonOptions);
    });
}
