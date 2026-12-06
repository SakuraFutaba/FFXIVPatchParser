using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text;

namespace FFXIVPatchParser;

public sealed partial class ClientFunctionIndex
{
    internal sealed record ImageImportSlot(string Name, uint? HintNameRva, ushort? Ordinal)
    {
        internal ClientInstructionToken? DescribeInitialValue(ulong value)
        {
            if (HintNameRva is uint nameRva && value == nameRva)
                return new($"RVA 0x{nameRva:X}", ClientInstructionTokenKind.StaticSymbol, nameRva);
            if (Ordinal is ushort ordinal && value == ((1UL << 63) | ordinal))
                return new($"0x{value:X}（序号 {ordinal}）", ClientInstructionTokenKind.Number);
            return null;
        }
    }
    private readonly Dictionary<uint, ImageImportSlot> importSlots = [];
    internal IEnumerable<uint> ImportSlotRvas => importSlots.Keys;
    internal ImageImportSlot? FindImportSlot(uint rva) => importSlots.GetValueOrDefault(rva);

    private void LoadImports(DirectoryEntry directory, bool delayed)
    {
        int stride = delayed ? 32 : 20;
        if (directory.Size < stride || !Map((uint)directory.RelativeVirtualAddress, false, out int offset, out int available)) return;
        var entries = image.AsSpan(offset, Math.Min(directory.Size, available));
        for (int i = 0; i <= entries.Length - stride; i += stride)
        {
            var entry = entries.Slice(i, stride);
            if (entry.IndexOfAnyExcept((byte)0) < 0) break;
            // x64 延迟导入通常使用 RVA；老式描述符则保存 32 位 VA。
            bool usesVa = delayed && (BinaryPrimitives.ReadUInt32LittleEndian(entry) & 1) == 0;
            uint name = ImportDescriptorRva(entry[(delayed ? 4 : 12)..], usesVa);
            uint slot = ImportDescriptorRva(entry[(delayed ? 12 : 16)..], usesVa);
            uint lookup = ImportDescriptorRva(entry[(delayed ? 16 : 0)..], usesVa);
            if (lookup == 0 && !delayed)
            {
                // 已绑定的 FirstThunk 可包含 DLL 地址，不能用它代替缺失的查找表。
                if (BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]) != 0) continue;
                lookup = slot;
            }
            if (slot == 0 || lookup == 0 || ImportString(name) is not { } dll ||
                !Map(slot, false, out _, out int slotBytes) || !Map(lookup, false, out int table, out int lookupBytes)) continue;
            for (int j = 0; j <= Math.Min(slotBytes, lookupBytes) - 8; j += 8)
            {
                ulong thunk = BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(table + j));
                if (thunk == 0) break;
                uint? hintName = null;
                ushort? ordinal = null;
                string label;
                if ((thunk >> 63) != 0 && (thunk & 0x7FFFFFFFFFFF0000UL) == 0)
                {
                    ordinal = (ushort)thunk;
                    label = $"#{ordinal}";
                }
                else if (thunk <= uint.MaxValue - 2 && ImportString((uint)thunk + 2) is { } symbol)
                {
                    hintName = (uint)thunk;
                    label = symbol;
                }
                else continue;
                importSlots.TryAdd(slot + (uint)j, new($"{dll}!{label}", hintName, ordinal));
            }
        }
    }

    private uint ImportDescriptorRva(ReadOnlySpan<byte> field, bool usesVa)
    {
        uint value = BinaryPrimitives.ReadUInt32LittleEndian(field);
        return !usesVa ? value : value >= ImageBase ? (uint)(value - ImageBase) : 0;
    }

    private string? ImportString(uint rva)
    {
        if (rva == 0 || !Map(rva, false, out int offset, out int size)) return null;
        var bytes = image.AsSpan(offset, Math.Min(4096, size));
        int end = bytes.IndexOf((byte)0);
        if (end <= 0 || bytes[..end].IndexOfAnyExceptInRange((byte)0x21, (byte)0x7E) >= 0) return null;
        return Encoding.ASCII.GetString(bytes[..end]);
    }
}
