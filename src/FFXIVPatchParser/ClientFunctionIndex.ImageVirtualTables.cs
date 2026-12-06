using System.Buffers.Binary;

namespace FFXIVPatchParser;

public sealed partial class ClientFunctionIndex
{
    public sealed partial class ImageListing
    {
        private readonly Dictionary<uint, ClientImageVirtualTable> imageVirtualTables = [];
        private readonly Dictionary<uint, ClientImageVirtualSlot> imageVirtualSlots = [];

        private uint? MappedPointerTarget(ulong va)
        {
            if (va < owner.ImageBase || va - owner.ImageBase > uint.MaxValue) return null;
            uint rva = (uint)(va - owner.ImageBase);
            return FindSpan(rvaSpans, rva, file: false) != null ? rva : null;
        }

        private void IndexImageVirtualTables(CancellationToken token)
        {
            // 同一地址可以有多个别名，槽位归属由构建内已定位的表首地址决定。
            var starts = owner.Signatures.Where(item => item.Kind == "VirtualTable" && item.TargetRva.HasValue)
                .Select(item => (Rva: item.TargetRva!.Value, item.Name))
                .Concat(owner.TransferredSymbols.Where(item => item.Kind == "VirtualTable" && item.TargetRva.HasValue)
                    .Select(item => (Rva: item.TargetRva!.Value, item.Name)))
                .GroupBy(item => item.Rva).Select(group => group.OrderByDescending(item => TableOwners(item.Name).Base != null).First())
                .OrderBy(item => item.Rva).ToArray();
            if (starts.Length == 0) return;
            var metadata = DeclaredVirtualTableTypes.Value is { } definitions && definitions.Build == owner.Build ? definitions : null;
            var scanned = new List<(uint Start, string Name, string Owner, string? Base, int Slots, bool Complete)>(starts.Length);
            for (int i = 0; i < starts.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var (start, name) = starts[i];
                if (!owner.sections.Any(section => section.Name == ".rdata" && start >= (uint)section.VirtualAddress &&
                    (long)start - section.VirtualAddress < section.VirtualSize)) continue;
                if ((start & 7) != 0 || !owner.Map(start, false, out int raw, out int bytesAvailable)) continue;
                long limit = i + 1 == starts.Length ? bytesAvailable : Math.Min((long)bytesAvailable, starts[i + 1].Rva - start);
                var (tableOwner, baseName) = TableOwners(name);
                string layout = baseName ?? tableOwner;
                int? declared = baseName == null ? metadata?.Find(layout)?.SlotCount :
                    metadata?.Find(tableOwner)?.SecondaryCounts?.GetValueOrDefault(NormalizeSymbolName(baseName)) is > 0 and var ownLength
                        ? ownLength : metadata?.Find(layout)?.SlotCount;
                if (declared is > 0) limit = Math.Min(limit, declared.Value * 8L);
                int slots = 0;
                bool complete = true;
                for (int delta = 0; delta + 8 <= limit; delta += 8)
                {
                    uint slot = start + (uint)delta;
                    if (delta != 0 && (owner.signatureNames.ContainsKey(slot) ||
                        declared is not > 0 && IncomingReferenceCount(slot) > 0)) break;
                    ulong va = BinaryPrimitives.ReadUInt64LittleEndian(owner.image.AsSpan(raw + delta));
                    if (va < owner.ImageBase || va - owner.ImageBase > uint.MaxValue ||
                        !owner.Map((uint)(va - owner.ImageBase), true, out _, out _)) break;
                    uint targetRva = (uint)(va - owner.ImageBase);
                    if (owner.FindUnwind(targetRva) is { } range && range.Start != targetRva)
                    {
                        complete = false;
                        break;
                    }
                    if (!pointerLocations.Contains(slot))
                    {
                        complete = false;
                        break;
                    }
                    slots++;
                }
                if (declared > slots) complete = false;
                if (slots > 0) scanned.Add((start, name, tableOwner, baseName, slots, complete));
            }

            var primarySizes = scanned.Where(table => table.Base == null && table.Complete)
                .GroupBy(table => NormalizeSymbolName(table.Owner), StringComparer.Ordinal)
                .Where(group => group.Select(table => table.Slots).Distinct().Take(2).Count() == 1)
                .ToDictionary(group => group.Key, group => group.First().Slots, StringComparer.Ordinal);
            foreach (var (start, name, tableOwner, baseName, scannedSlots, complete) in scanned)
            {
                int slots = scannedSlots;
                bool completeSize = complete;
                string prefix = tableOwner;
                if (baseName != null)
                {
                    prefix += "___" + baseName;
                    if (primarySizes.TryGetValue(NormalizeSymbolName(baseName), out int baseSize) && baseSize <= slots)
                    {
                        slots = baseSize;
                        completeSize = true;
                    }
                }
                imageVirtualTables.Add(start, new(start, name, slots, completeSize));
                for (int slot = 0; slot < slots; slot++)
                {
                    var member = metadata?.FindMember(baseName ?? tableOwner, slot);
                    imageVirtualSlots.Add(start + (uint)slot * 8, new(start, slot, $"{prefix}.vf{slot}")
                    {
                        DeclaredName = member != null ? $"{prefix}.{member.Name}" : null,
                        Prototype = member?.Prototype
                    });
                }
            }
        }

        private static (string Owner, string? Base) TableOwners(string name)
        {
            const string marker = ".VirtualTable";
            int index = name.IndexOf(marker, StringComparison.Ordinal);
            if (index < 0) return (name, null);
            string owner = name[..index];
            string suffix = name[(index + marker.Length)..].TrimStart('.');
            if (suffix.Length == 0) return (owner, null);
            string baseName = owner.StartsWith("FFXIV.", StringComparison.Ordinal) &&
                !suffix.StartsWith("FFXIV.", StringComparison.Ordinal) ? $"FFXIV.{suffix}" : suffix;
            return (owner, baseName);
        }
    }
}
