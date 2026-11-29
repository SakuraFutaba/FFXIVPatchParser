using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace FFXIVPatchParser;

public static class OpcodeResearch
{
    private sealed record DispatchRow(int Slot, int Opcode, int VirtualOffset, int? VirtualEntryRva, int BranchRva,
        int? ZoneVirtualRva, int? ZoneBranchRva);
    private sealed record PacketName(int Slot, string Name, string Comment);
    private sealed record PacketNames(string ExecutableSha256, PacketName[] Packets);

    private static readonly ResearchColumn[] Columns =
    [
        new("PacketID", Numeric: true), new("Opcode", Numeric: true), new("虚表字节偏移", Numeric: true),
        new("分支 RVA", Numeric: true), new("Zone 虚函数 RVA", Numeric: true),
        new("Zone 分支 RVA", Numeric: true), new("Packet名"), new("注释", Wide: true), new("Zone 分支起始字节")
    ];

    public static ResearchTable Read(LocalGameSource? source = null, CancellationToken token = default)
    {
        if (source?.FindGameExecutable() is not { } path)
            return new ResearchTable(Columns, [], "连接游戏目录可从客户端读取 Opcode。");

        try
        {
            token.ThrowIfCancellationRequested();
            using var executable = File.OpenRead(path);
            var names = ReadNames(executable);
            using var pe = new PEReader(executable);
            var dispatch = ReadDispatch(pe, token, out var branchBytes);
            var headers = pe.PEHeaders;
            var fileLength = executable.Length;
            var rows = new List<IReadOnlyList<string>>(dispatch.Count);
            var offsets = new List<long?[]>(dispatch.Count);
            long? FileOffset(int? rva) => GetFileOffset(headers, rva, fileLength);

            foreach (var row in dispatch)
            {
                var packet = names.GetValueOrDefault(row.Slot);
                var zoneOffset = FileOffset(row.ZoneBranchRva);
                rows.Add([$"{row.Slot}", $"{row.Opcode}", $"0x{row.VirtualOffset:X4}",
                    $"0x{row.BranchRva:X}", FormatRva(row.ZoneVirtualRva), FormatRva(row.ZoneBranchRva),
                    string.IsNullOrWhiteSpace(packet?.Name) ? $"Unk{row.Slot}" : packet.Name, packet?.Comment ?? "",
                    row.ZoneBranchRva is { } zone ? branchBytes.GetValueOrDefault(zone, "") : ""]);
                offsets.Add([null, null, FileOffset(row.VirtualEntryRva), FileOffset(row.BranchRva),
                    FileOffset(row.ZoneVirtualRva), zoneOffset, null, null, zoneOffset]);
            }
            return new ResearchTable(Columns, rows, "", offsets);
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or InvalidDataException or OverflowException)
        {
            return new ResearchTable(Columns, [], $"本机映射未加载 · {ex.Message}");
        }
    }

    private static Dictionary<int, PacketName> ReadNames(Stream executable)
    {
        using var stream = typeof(OpcodeResearch).Assembly.GetManifestResourceStream(
            "FFXIVPatchParser.Definitions.OpcodeResearch.Cn758.json");
        if (stream == null)
            return [];
        var names = JsonSerializer.Deserialize<PacketNames>(stream)
            ?? throw new InvalidDataException("封包名称数据为空。");
        var sha256 = Convert.ToHexString(SHA256.HashData(executable));
        executable.Position = 0;
        return string.Equals(names.ExecutableSha256, sha256, StringComparison.OrdinalIgnoreCase)
            ? names.Packets.ToDictionary(packet => packet.Slot)
            : [];
    }

    private static string FormatRva(int? rva) => rva is { } address ? $"0x{address:X}" : "";

    private static long? GetFileOffset(PEHeaders headers, int? rva, long fileLength)
    {
        if (rva is not { } address) return null;
        var index = headers.GetContainingSectionIndex(address);
        if (index < 0) return null;
        var section = headers.SectionHeaders[index];
        var delta = (long)address - section.VirtualAddress;
        var offset = (long)section.PointerToRawData + delta;
        return delta >= 0 && delta < section.SizeOfRawData && offset >= 0 && offset < fileLength ? offset : null;
    }

    private static List<DispatchRow> ReadDispatch(PEReader pe, CancellationToken token, out Dictionary<int, string> branchBytes)
    {
        var headers = pe.PEHeaders;
        if (headers.CoffHeader.Machine != Machine.Amd64)
            throw new InvalidDataException("需要 x64 客户端。");
        var code = headers.SectionHeaders.FirstOrDefault(s => s.Name == ".text");
        if (code.SizeOfRawData < 50)
            throw new InvalidDataException("找不到代码节。");
        var bytes = pe.GetSectionData(code.VirtualAddress).GetContent().AsSpan();
        ReadOnlySpan<byte> prefix = [0x49,0x8B,0x40,0x10,0x4C,0x8B,0x50,0x38,0x41,0x0F,0xB7,0x42,0x02,0x83,0xC0];
        var index = bytes.IndexOf(prefix);
        if (index < 0 || bytes[(index + 1)..].IndexOf(prefix) >= 0 || index > bytes.Length - 50)
            throw new InvalidDataException("无法唯一识别分发表。");
        var head = bytes[index..];
        int rva = checked(code.VirtualAddress + index);
        if (head[16] != 0x3D || !head.Slice(21,2).SequenceEqual(new byte[]{0x0F,0x87}) ||
            !head.Slice(27,3).SequenceEqual(new byte[]{0x4C,0x8D,0x1D}) ||
            checked(rva + 34 + Int(head,30)) != 0 ||
            !head.Slice(34,6).SequenceEqual(new byte[]{0x48,0x98,0x45,0x8B,0x8C,0x83}) ||
            !head.Slice(44,6).SequenceEqual(new byte[]{0x4D,0x03,0xCB,0x41,0xFF,0xE1}))
            throw new InvalidDataException("分发表指令布局有变化。");
        int first = -(sbyte)head[15], count = checked(Int(head,17) + 1);
        int defaultRva = checked(rva + 27 + Int(head,23));
        int offset = checked(Int(head,40) - code.VirtualAddress);
        if (first < 0 || count <= 0 || count > 65536 - first || offset < 0 || offset > bytes.Length - count * 4)
            throw new InvalidDataException("跳表长度或地址超出范围。");
        ReadOnlySpan<byte> branch = [0x48,0x8B,0x01,0x4D,0x8D,0x4A,0x10,0x48,0xFF];
        int zoneTable = FindZoneTable(bytes, code.VirtualAddress, first, count);
        ReadOnlySpan<byte> virtualTable = FindVirtualTable(bytes, code.VirtualAddress, pe, out var virtualTableRva);
        ulong imageBase = headers.PEHeader!.ImageBase;
        var result = new List<DispatchRow>();
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            int bodyRva = Int(bytes, offset + i * 4);
            if (bodyRva == defaultRva) continue;
            int start = checked(bodyRva - code.VirtualAddress);
            if (start < 0 || start > bytes.Length - 14 || !bytes.Slice(start,9).SequenceEqual(branch))
                throw new InvalidDataException($"跳表索引 {i} 的分支格式未知。");
            int displacement = bytes[start + 9] switch
            {
                0x60 => (sbyte)bytes[start + 10],
                0xA0 => Int(bytes, start + 10),
                _ => -1
            };
            if (displacement < 16 || displacement % 8 != 0)
                throw new InvalidDataException($"跳表索引 {i} 的虚表偏移无效。");
            int? zoneHandler = null, virtualHandler = null, virtualEntry = null;
            if (zoneTable >= 0)
            {
                int handler = Int(bytes, zoneTable + i * 4);
                if (handler >= code.VirtualAddress && (long)handler - code.VirtualAddress < bytes.Length)
                    zoneHandler = handler;
            }
            if (displacement <= virtualTable.Length - 8)
            {
                virtualEntry = checked(virtualTableRva + displacement);
                ulong address = BinaryPrimitives.ReadUInt64LittleEndian(virtualTable[displacement..]);
                if (address >= imageBase && address - imageBase >= (ulong)code.VirtualAddress &&
                    address - imageBase < (ulong)code.VirtualAddress + (ulong)bytes.Length)
                    virtualHandler = (int)(address - imageBase);
            }
            result.Add(new DispatchRow(displacement / 8 - 2, first + i, displacement, virtualEntry, bodyRva, virtualHandler, zoneHandler));
        }
        branchBytes = ReadBranchPrefixes(bytes, code.VirtualAddress, result, zoneTable);
        return result;
    }

    private static Dictionary<int, string> ReadBranchPrefixes(ReadOnlySpan<byte> code, int codeRva,
        IReadOnlyList<DispatchRow> rows, int zoneTable)
    {
        const int previewLength = 16;
        var starts = rows.Select(row => row.ZoneBranchRva).OfType<int>().Distinct().Order().ToArray();
        var prefixes = new Dictionary<int, string>(starts.Length);
        for (var index = 0; index < starts.Length; index++)
        {
            var start = starts[index] - codeRva;
            var end = index + 1 < starts.Length ? starts[index + 1] - codeRva : code.Length;
            if (zoneTable > start) end = Math.Min(end, zoneTable);
            var data = code.Slice(start, Math.Min(previewLength, end - start));
            prefixes.Add(starts[index], BitConverter.ToString(data.ToArray()).Replace('-', ' '));
        }
        return prefixes;
    }

    private static int FindZoneTable(ReadOnlySpan<byte> bytes, int codeRva, int first, int count)
    {
        ReadOnlySpan<byte> suffix = [0x49,0x63,0xC7,0x8B,0x8C,0x82];
        int found = -1;
        for (int position = 0; position < bytes.Length;)
        {
            int match = bytes[position..].IndexOf(suffix);
            if (match < 0) break;
            int at = position + match;
            position = at + 1;
            if (at < 27 || at > bytes.Length - 15) continue;
            var head = bytes[(at - 27)..];
            if (!head[..3].SequenceEqual(new byte[]{0x41,0x83,0xC7}) || -(sbyte)head[3] != first ||
                !head.Slice(7,3).SequenceEqual(new byte[]{0x41,0x81,0xFF}) || Int(head,10) != count - 1 ||
                !head.Slice(14,2).SequenceEqual(new byte[]{0x0F,0x87}) ||
                !head.Slice(20,3).SequenceEqual(new byte[]{0x48,0x8D,0x15}) ||
                (long)codeRva + at + Int(head,23) != 0 ||
                !head.Slice(37,5).SequenceEqual(new byte[]{0x48,0x03,0xCA,0xFF,0xE1})) continue;
            var offset = (long)Int(head,33) - codeRva;
            if (offset < 0 || offset > bytes.Length - count * 4L || found >= 0) return -1;
            found = (int)offset;
        }
        return found;
    }

    private static ReadOnlySpan<byte> FindVirtualTable(ReadOnlySpan<byte> bytes, int codeRva, PEReader pe, out int tableRva)
    {
        tableRva = 0;
        ReadOnlySpan<byte> suffix = [0x4C,0x8B,0xC7,0x33,0xD2,0x48,0x89,0x74,0x24,0x30,0x48,0x8D,0x4C,0x24,0x30,0xE8];
        int at = bytes.IndexOf(suffix);
        if (at < 7 || bytes[(at + 1)..].IndexOf(suffix) >= 0 ||
            !bytes.Slice(at - 7,3).SequenceEqual(new byte[]{0x48,0x8D,0x35})) return [];
        long rva = (long)codeRva + at + Int(bytes,at - 4);
        var section = pe.PEHeaders.SectionHeaders.FirstOrDefault(s => s.Name == ".rdata");
        if (rva < section.VirtualAddress || rva >= (long)section.VirtualAddress + section.SizeOfRawData) return [];
        tableRva = (int)rva;
        return pe.GetSectionData(tableRva).GetContent().AsSpan();
    }

    private static int Int(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4));
}
