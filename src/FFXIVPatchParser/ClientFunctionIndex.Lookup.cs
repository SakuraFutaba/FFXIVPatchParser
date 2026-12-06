using System.Buffers.Binary;
using System.Globalization;
using Iced.Intel;

namespace FFXIVPatchParser;

public sealed record ClientBinaryMatch(long FileOffset, uint? Rva, string Section, bool Executable, string Bytes);
public sealed record ClientAddressReference(uint Rva, uint FunctionRva, string Function, string Kind, string Instruction);

public sealed partial class ClientFunctionIndex
{
    public bool IsExecutableRva(uint rva) => Map(rva, true, out _, out _);

    public IReadOnlyList<ClientBinaryMatch> FindBinaryPattern(string input, bool codeOnly, int limit,
        CancellationToken token = default, long? startFileOffset = null, bool upwards = false,
        IProgress<double>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var pattern = ParseLookupPattern(input);
        var result = new List<ClientBinaryMatch>();
        var ranges = new List<(int Start, int Length)>();
        if (!codeOnly) ranges.Add((0, image.Length));
        else foreach (var section in sections)
            if (Map(unchecked((uint)section.VirtualAddress), true, out int start, out int length))
                ranges.Add((start, length));

        var windows = ranges.Select(range =>
        {
            int first = range.Start;
            int last = range.Start + range.Length - pattern.Values.Length;
            if (startFileOffset is long boundary)
            {
                int position = (int)Math.Clamp(boundary, -1, image.Length);
                if (upwards) last = Math.Min(last, position - 1);
                else first = Math.Max(first, position + 1);
            }
            return (First: first, Last: last);
        }).Where(range => range.First <= range.Last).OrderBy(range => range.First).ToArray();
        long remaining = windows.Sum(window => (long)window.Last - window.First + 1);
        long done = 0;
        foreach (var (first, last) in upwards ? windows.Reverse() : windows)
        {
            // 分块调用向量化匹配，避免单次查找跨越整个映像而无法更新进度。
            int cursor = upwards ? last : first;
            while (cursor >= first && cursor <= last && result.Count < limit)
            {
                token.ThrowIfCancellationRequested();
                int low = upwards ? Math.Max(first, cursor - 262143) : cursor;
                int high = upwards ? cursor : Math.Min(last, cursor + 262143);
                FindMatches(low, high);
                cursor = upwards ? low - 1 : high + 1;
                done += high - low + 1;
                progress?.Report((double)done / remaining);
            }
            if (result.Count == limit) break;
        }
        return result;

        void FindMatches(int first, int last)
        {
            var anchor = pattern.Values.AsSpan(pattern.AnchorStart, pattern.AnchorLength);
            for (int offset = upwards ? last : first; offset >= first && offset <= last; offset += upwards ? -1 : 1)
            {
                token.ThrowIfCancellationRequested();
                if (!anchor.IsEmpty)
                {
                    int left = upwards ? first : offset;
                    int right = upwards ? offset : last;
                    var candidates = image.AsSpan(left + pattern.AnchorStart, right - left + anchor.Length);
                    int candidate = upwards ? candidates.LastIndexOf(anchor) : candidates.IndexOf(anchor);
                    if (candidate < 0) break;
                    offset = left + candidate;
                }
                bool matches = true;
                for (int i = 0; i < pattern.Values.Length; i++)
                {
                    if ((image[offset + i] & pattern.Mask[i]) == pattern.Values[i]) continue;
                    matches = false;
                    break;
                }
                if (!matches) continue;
                int fileOffset = offset;
                var mapped = DescribeByte(fileOffset);
                int preview = Math.Min(pattern.Values.Length, 16);
                string hex = string.Join(' ', Enumerable.Range(0, preview)
                    .Select(i => image[fileOffset + i].ToString("X2", CultureInfo.InvariantCulture)));
                result.Add(new(fileOffset, mapped.Rva, mapped.Section, mapped.Executable,
                    preview < pattern.Values.Length ? hex + " …" : hex));
                if (result.Count == limit) break;
            }
        }
    }

    private static (byte[] Values, byte[] Mask, int AnchorStart, int AnchorLength) ParseLookupPattern(string input)
    {
        var words = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) throw new FormatException("请输入十六进制字节。");
        if (words.Length == 1 && words[0].Length > 2 && !words[0].StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            string compact = words[0];
            if ((compact.Length & 1) != 0) throw new FormatException("连续十六进制字节需要偶数个字符。");
            words = Enumerable.Range(0, compact.Length / 2).Select(i => compact.Substring(i * 2, 2)).ToArray();
        }
        if (words.Length > 1024) throw new FormatException("单次最多查找 1,024 个字节。");
        var values = new byte[words.Length];
        var mask = new byte[words.Length];
        int bestStart = 0, bestLength = 0, runStart = 0;
        for (int i = 0; i < words.Length; i++)
        {
            var word = words[i].AsSpan();
            if (word.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) word = word[2..];
            if (word is "?") word = "??";
            if (word.Length != 2) throw new FormatException($"无效的字节或通配符：{words[i]}。");
            for (int digit = 0; digit < 2; digit++)
            {
                if (word[digit] == '?') continue;
                if (!byte.TryParse(word.Slice(digit, 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte value))
                    throw new FormatException($"无效的十六进制字节：{words[i]}。");
                int shift = (1 - digit) * 4;
                mask[i] |= (byte)(0xF << shift);
                values[i] |= (byte)(value << shift);
            }
            if (mask[i] != 255) runStart = i + 1;
            else if (i + 1 - runStart > bestLength)
                (bestStart, bestLength) = (runStart, i + 1 - runStart);
        }
        if (!mask.Any(value => value != 0)) throw new FormatException("至少需要一个固定的十六进制位。");
        return (values, mask, bestStart, bestLength);
    }

    private (uint? Rva, string Section, bool Executable) DescribeByte(int offset)
    {
        foreach (var section in sections)
        {
            long delta = (long)offset - section.PointerToRawData;
            if (delta < 0 || delta >= section.SizeOfRawData) continue;
            uint rva = unchecked((uint)section.VirtualAddress + (uint)delta);
            return Map(rva, false, out var mapped, out _) && mapped == offset
                ? (rva, section.Name, Map(rva, true, out _, out _))
                : (null, section.Name, false);
        }
        return (null, "", false);
    }

    public IReadOnlyList<ClientAddressReference> ReadAddressReferences(uint target, ClientFunctionAnalysis? active,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var candidates = new Dictionary<uint, ClientFunctionEntry>();
        foreach (var section in sections)
        {
            uint first = unchecked((uint)section.VirtualAddress);
            if (!Map(first, true, out int offset, out int size)) continue;
            var bytes = image.AsSpan(offset, size);
            for (int i = 0; i < bytes.Length - 1; i++)
            {
                if ((i & 0x3ffff) == 0) token.ThrowIfCancellationRequested();
                long rva = (long)first + i;
                if (bytes[i] is (>= 0x70 and <= 0x7F) or 0xEB or (>= 0xE0 and <= 0xE3) &&
                    rva + 2 + unchecked((sbyte)bytes[i + 1]) == target)
                    AddCandidate((uint)rva);
                // RIP 相对位移后最多还跟一个立即数，真正的操作数在解码后逐个核验。
                if (i <= bytes.Length - 4 && target - rva - 4 - BinaryPrimitives.ReadInt32LittleEndian(bytes[i..]) is >= 0 and <= 8)
                    AddCandidate((uint)rva);
            }
        }
        foreach (uint pointer in relocatedPointers)
            if (Map(pointer, true, out int offset, out int size) && size >= sizeof(ulong) &&
                BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(offset)) == ImageBase + target)
                AddCandidate(pointer);
        var result = new Dictionary<uint, ClientAddressReference>();
        foreach (var caller in candidates.Values)
        {
            token.ThrowIfCancellationRequested();
            if (caller.Rva == active?.Entry.Rva || FunctionRanges(caller).Sum(range => (long)range.End - range.Start) > 2 * 1024 * 1024)
                continue;
            var disassembled = Disassemble(caller, token);
            AddMatches(disassembled);
        }
        if (active != null) AddMatches(active);
        AddSignatureReferences(target, result, token);
        return result.Values.OrderBy(row => row.Rva).ToArray();

        void AddCandidate(uint operandRva)
        {
            if (FindFunction(operandRva) is { } function) candidates.TryAdd(function.Rva, function);
        }

        void AddMatches(ClientFunctionAnalysis function)
        {
            foreach (var row in function.Instructions)
            {
                token.ThrowIfCancellationRequested();
                var encoding = row.Encoding;
                string? kind = row.TargetRva == target ? row.Flow == nameof(FlowControl.Call) ? "调用" : "跳转" : null;
                if (kind == null && encoding.IsIPRelativeMemoryOperand && encoding.IPRelativeMemoryAddress == target)
                    kind = encoding.Mnemonic == Mnemonic.Lea ? "取地址" : "引用数据";
                if (kind == null && (encoding.Op0Kind == OpKind.Memory || encoding.Op1Kind == OpKind.Memory) &&
                    encoding.MemoryBase == Register.None && encoding.MemoryIndex == Register.None &&
                    OperandAddress(row, OpKind.Memory, encoding.MemoryDisplacement64) == target)
                    kind = encoding.Mnemonic == Mnemonic.Lea ? "取地址" : "引用数据";
                if (kind == null && encoding.OpCount > 1 && encoding.Op1Kind == OpKind.Immediate64 &&
                    OperandAddress(row, OpKind.Immediate64, encoding.Immediate64) == target)
                    kind = "取地址";
                if (kind != null && !result.ContainsKey(row.Rva))
                    result.Add(row.Rva, new(row.Rva, function.Entry.Rva, function.Entry.Name, kind, FormatReferenceInstruction(row)));
            }
        }
    }

    private void AddSignatureReferences(uint target, Dictionary<uint, ClientAddressReference> references, CancellationToken token)
    {
        foreach (var signature in Signatures)
        {
            if (signature.TargetRva != target || signature.AppliedOffsets.Count == 0) continue;
            foreach (uint site in signature.MatchRvas)
            {
                token.ThrowIfCancellationRequested();
                uint? operand = FindFinalSignatureOperand(signature, site);
                if (operand is not { } field || !Map(field, true, out _, out _)) continue;
                if (DecodeSignatureReference(field, target, references) is not { } match) continue;
                var function = FindFunction(match.Rva);
                references.TryAdd(match.Rva, new(match.Rva, function?.Rva ?? match.Rva,
                    function?.Name ?? $"sub_{match.Rva:X}", match.Kind, FormatReferenceInstruction(match.Row)));
            }
        }
    }

    private uint? FindFinalSignatureOperand(ClientSignatureResult signature, uint current)
    {
        uint operand = 0;
        foreach (int displacement in signature.AppliedOffsets)
        {
            long field = (long)current + displacement;
            if (field < 0 || field > uint.MaxValue ||
                !Map((uint)field, false, out int offset, out int available) || available < sizeof(int)) return null;
            long destination = field + sizeof(int) + BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset));
            if (destination < 0 || destination > uint.MaxValue) return null;
            (operand, current) = ((uint)field, (uint)destination);
        }
        return current == signature.TargetRva ? operand : null;
    }

    private (uint Rva, string Kind, ClientFunctionInstruction Row)? DecodeSignatureReference(
        uint operand, uint target, IReadOnlyDictionary<uint, ClientAddressReference> references)
    {
        (uint Rva, string Kind, ClientFunctionInstruction Row)? match = null;
        // 清单给出了已核对的 rel32 字段。按指令最大长度回退，只接受确实使用同一字段和目标的解码。
        uint first = operand - Math.Min(operand, 15 - sizeof(int));
        for (uint start = first; start < operand; start++)
        {
            if (!Map(start, true, out int offset, out int available)) continue;
            var decoder = Decoder.Create(64, new ByteArrayCodeReader(image, offset, Math.Min(15, available)));
            decoder.IP = start;
            decoder.Decode(out var instruction);
            if (instruction.IsInvalid) continue;
            var constants = decoder.GetConstantOffsets(in instruction);
            uint? branch = NearTarget(instruction);
            bool direct = branch == target && constants.ImmediateSize == sizeof(int) &&
                start + constants.ImmediateOffset == operand;
            bool memory = instruction.IsIPRelativeMemoryOperand && instruction.IPRelativeMemoryAddress == target &&
                constants.DisplacementSize == sizeof(int) && start + constants.DisplacementOffset == operand;
            if (!direct && !memory) continue;
            if (references.ContainsKey(start)) return null;
            // 可选的 REX 前缀会产生同操作码、同终点的解码。语义真正歧义时不推断指令边界。
            if (match is { } prior)
            {
                if (prior.Row.Encoding.Mnemonic != instruction.Mnemonic || prior.Row.Encoding.NextIP != instruction.NextIP)
                    return null;
                continue;
            }
            string kind = direct ? instruction.FlowControl == FlowControl.Call ? "调用" : "跳转"
                : instruction.Mnemonic == Mnemonic.Lea ? "取地址" : "引用数据";
            match = (start, kind, new(start, offset, "", "", instruction.FlowControl.ToString(), branch, null)
            {
                Encoding = instruction,
                ConstantOffsets = constants
            });
        }
        return match;
    }

    private string FormatReferenceInstruction(ClientFunctionInstruction row) =>
        string.Concat(FormatInstruction(row).Select(token => token.Text));
}
