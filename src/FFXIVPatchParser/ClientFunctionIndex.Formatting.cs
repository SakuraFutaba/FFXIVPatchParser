using System.Buffers.Binary;
using System.Globalization;
using System.Reflection.PortableExecutable;
using Iced.Intel;

namespace FFXIVPatchParser;

public enum ClientInstructionTokenKind
{
    Text, Keyword, Mnemonic, Register, Number, Address, Punctuation, OperandEncoding,
    FunctionSymbol, VirtualTableSymbol, InstanceSymbol, StaticSymbol, Type, Field, String, ReferenceCount, JumpCount, MemoryValueLabel,
    OperandQualifier
}

public readonly record struct ClientInstructionToken(string Text, ClientInstructionTokenKind Kind, uint? AddressRva = null)
{
    public bool IsInstructionPrefix { get; init; }
    public int? OperandIndex { get; init; }
    public Register OperandRegister { get; init; }
    public ulong? RawNumber { get; init; }
    public int NumberByteCount { get; init; }
    public ReadOnlyMemory<byte> RawNumberBytes { get; init; }
    public bool IsNegativeLiteral { get; init; }
    public bool IsFloatingLiteral { get; init; }
}

public sealed partial class ClientFunctionIndex
{
    public const ulong LargeIntegerHexThreshold = 0x10000000;
    // 国服 7.59 有操作数的指令，助记符含前缀的 P95 为 5 个字符。
    public const int DefaultInstructionOperandColumn = 5 + 1;
    [ThreadStatic] private static IntelFormatter? hexFormatter;
    [ThreadStatic] private static IntelFormatter? decimalFormatter;
    [ThreadStatic] private static MasmFormatter? dosFormatter;
    private readonly HashSet<uint> relocatedPointers;

    public ClientInstructionToken[] FormatInstruction(ClientFunctionInstruction row, bool hexadecimal = false,
        Func<uint, string?>? resolveName = null, int operandColumn = 0, bool showMemoryInitialValue = false)
    {
        var instruction = row.Encoding;
        if (instruction.IsInvalid) return [new(row.Text, ClientInstructionTokenKind.Text)];
        var formatter = GetInstructionFormatter(hexadecimal);
        formatter.Options.FirstOperandCharIndex = operandColumn;
        var output = new InstructionTokenOutput(this, row, resolveName, automaticRadix: !hexadecimal);
        formatter.Format(in instruction, output);
        if (inlineExcelSheets.TryGetValue(row.Rva, out var sheet))
            output.Tokens.Add(new("  ·  " + sheet, ClientInstructionTokenKind.Keyword));
        if (showMemoryInitialValue && output.MemoryAddress is uint slot &&
            FormatMemoryInitialValue(instruction, slot, hexadecimal, resolveName) is { } initialValue)
        {
            output.Tokens.Add(new(" ; 初值 ", ClientInstructionTokenKind.MemoryValueLabel));
            output.Tokens.Add(initialValue);
            if (instruction.MemorySize is MemorySize.Float32 or MemorySize.Float64 && initialValue.RawNumber is ulong bits &&
                ClientFloatingConstants.Describe(bits, initialValue.NumberByteCount) is { } meaning)
                output.Tokens.Add(new(" ; " + meaning, ClientInstructionTokenKind.Keyword));
        }
        return output.Tokens.ToArray();
    }

    public string FormatInstructionOperand(ClientFunctionInstruction row, int operand, bool hexadecimal)
    {
        var instruction = row.Encoding;
        var output = new InstructionTokenOutput(this, row, null, useSymbols: false, automaticRadix: !hexadecimal);
        GetInstructionFormatter(hexadecimal).FormatOperand(in instruction, output, operand);
        return string.Concat(output.Tokens.Select(token => token.Text));
    }

    public ClientInstructionToken[] FormatDosInstruction(ClientFunctionInstruction row)
    {
        var formatter = dosFormatter ??= new MasmFormatter
        {
            Options =
            {
                UppercaseMnemonics = true,
                UppercaseRegisters = true,
                UppercaseHex = true,
                LeadingZeros = true,
                SmallHexNumbersInDecimal = false,
                FirstOperandCharIndex = DefaultInstructionOperandColumn,
                SpaceAfterOperandSeparator = true
            }
        };
        var output = new InstructionTokenOutput(this, row, null, useSymbols: false, automaticRadix: false);
        var instruction = row.Encoding;
        formatter.Format(in instruction, output);
        return output.Tokens.ToArray();
    }

    private static IntelFormatter GetInstructionFormatter(bool hexadecimal) =>
        hexadecimal ? hexFormatter ??= MakeFormatter(NumberBase.Hexadecimal)
                    : decimalFormatter ??= MakeFormatter(NumberBase.Decimal);

    private static IntelFormatter MakeFormatter(NumberBase numberBase)
    {
        var formatter = new IntelFormatter();
        formatter.Options.NumberBase = numberBase;
        formatter.Options.HexPrefix = "0x";
        formatter.Options.HexSuffix = "";
        formatter.Options.SmallHexNumbersInDecimal = false;
        formatter.Options.BranchLeadingZeros = false;
        formatter.Options.TabSize = 0;
        formatter.Options.SpaceAfterOperandSeparator = true;
        return formatter;
    }

    private sealed class InstructionTokenOutput(ClientFunctionIndex index, ClientFunctionInstruction row,
        Func<uint, string?>? resolveName, bool useSymbols = true, bool automaticRadix = true) : FormatterOutput
    {
        public List<ClientInstructionToken> Tokens { get; } = new(12);
        public uint? MemoryAddress { get; private set; }

        public override void Write(string text, FormatterTextKind kind) => Tokens.Add(new(text, kind switch
        {
            FormatterTextKind.Keyword => ClientInstructionTokenKind.OperandQualifier,
            FormatterTextKind.Prefix or FormatterTextKind.Decorator or
                FormatterTextKind.Directive => ClientInstructionTokenKind.Keyword,
            FormatterTextKind.Mnemonic => ClientInstructionTokenKind.Mnemonic,
            FormatterTextKind.Register => ClientInstructionTokenKind.Register,
            FormatterTextKind.Number or FormatterTextKind.SelectorValue => ClientInstructionTokenKind.Number,
            FormatterTextKind.FunctionAddress or FormatterTextKind.LabelAddress => ClientInstructionTokenKind.Address,
            FormatterTextKind.Punctuation or FormatterTextKind.Operator => ClientInstructionTokenKind.Punctuation,
            _ => ClientInstructionTokenKind.Text
        }));

        public override void WritePrefix(in Instruction instruction, string text, PrefixKind prefix) =>
            Tokens.Add(new(text, ClientInstructionTokenKind.Keyword) { IsInstructionPrefix = true });

        public override void WriteRegister(in Instruction instruction, int operand, int instructionOperand, string text, Register register) =>
            Tokens.Add(new(text, ClientInstructionTokenKind.Register) { OperandIndex = instructionOperand, OperandRegister = register });

        public override void WriteNumber(in Instruction instruction, int operand, int instructionOperand, string text,
            ulong value, NumberKind numberKind, FormatterTextKind kind)
        {
            var opKind = instructionOperand >= 0 ? instruction.GetOpKind(instructionOperand) : (OpKind?)null;
            if (value == 0xE0000000 && opKind is OpKind.Immediate32 or OpKind.Immediate32to64 or OpKind.Immediate64)
            {
                AddNumber("0xE0000000", value, opKind, numberKind, instructionOperand);
                return;
            }
            uint? address = opKind is { } operandKind ? index.OperandAddress(row, operandKind, value) : null;
            if (address == null && kind is not (FormatterTextKind.FunctionAddress or FormatterTextKind.LabelAddress or FormatterTextKind.SelectorValue) &&
                !(opKind == OpKind.Memory && IsAbsoluteMemory(instruction)))
            {
                if (automaticRadix)
                {
                    bool mask = opKind is >= OpKind.Immediate8 and <= OpKind.Immediate32to64 &&
                        instruction.Mnemonic is Mnemonic.And or Mnemonic.Or or Mnemonic.Xor or Mnemonic.Test;
                    text = FormatAutomaticInteger(text, mask);
                }
                AddNumber(text, value, opKind, numberKind, instructionOperand);
                return;
            }
            string? name = null;
            var tokenKind = ClientInstructionTokenKind.Address;
            if (useSymbols && address is { } rva)
            {
                name = resolveName?.Invoke(rva);
                if (!row.HasLocalBranchTarget)
                {
                    var symbol = index.ExactSymbol(rva, out tokenKind);
                    name ??= symbol;
                    if (index.FindStringLiteral(rva) is { } literal)
                    {
                        name = literal;
                        tokenKind = ClientInstructionTokenKind.String;
                    }
                }
                if (tokenKind == ClientInstructionTokenKind.Address && instruction.FlowControl == FlowControl.Call &&
                    index.Map(rva, true, out _, out _))
                {
                    name ??= $"sub_{rva:X}";
                    tokenKind = ClientInstructionTokenKind.FunctionSymbol;
                }
            }
            if (opKind == OpKind.Memory && address is uint memory)
            {
                MemoryAddress = memory;
            }
            Tokens.Add(new(name ?? $"0x{value:X}", tokenKind, address) { OperandIndex = instructionOperand });
        }

        private void AddNumber(string text, ulong value, OpKind? operand, NumberKind numberKind, int instructionOperand)
        {
            int width = operand switch
            {
                OpKind.Immediate8_2nd => row.ConstantOffsets.ImmediateSize2,
                >= OpKind.Immediate8 and <= OpKind.Immediate32to64 => row.ConstantOffsets.ImmediateSize,
                _ => 0
            };
            if (width == 0)
                width = numberKind switch
                {
                    NumberKind.Int8 or NumberKind.UInt8 => 1,
                    NumberKind.Int16 or NumberKind.UInt16 => 2,
                    NumberKind.Int32 or NumberKind.UInt32 => 4,
                    _ => 8
                };
            ulong bits = width == 8 ? value : value & ((1UL << (width * 8)) - 1);
            bool negative = text.StartsWith('-') || Tokens is [.., { Kind: ClientInstructionTokenKind.Punctuation, Text: "-" }];
            Tokens.Add(new(text, ClientInstructionTokenKind.Number)
            {
                OperandIndex = instructionOperand, RawNumber = bits, NumberByteCount = width, IsNegativeLiteral = negative
            });
        }
    }

    private ClientInstructionToken? FormatMemoryInitialValue(in Instruction instruction, uint rva, bool hexadecimal,
        Func<uint, string?>? resolveName)
    {
        if (instruction.Mnemonic == Mnemonic.Lea || instruction.SegmentPrefix is Register.FS or Register.GS) return null;
        int size = instruction.MemorySize.GetSize();
        bool pointer = size == sizeof(ulong) && cachedListing?.IsRelocatedPointer(rva) == true;
        if (size <= 0) return null;
        if (size is not (1 or 2 or 4 or 8))
        {
            byte[] bytesToRead = new byte[size <= 64 ? size : 16];
            if (!ReadInitialMemory(rva, bytesToRead, size)) return null;
            var prefix = bytesToRead.AsSpan(0, Math.Min(size, 16));
            string hexBytes = BitConverter.ToString(prefix.ToArray()).Replace('-', ' ');
            return new(size == prefix.Length ? hexBytes : $"{hexBytes} …（{size} 字节）", ClientInstructionTokenKind.Text)
            {
                RawNumberBytes = size <= 64 ? bytesToRead : default,
                NumberByteCount = size <= 64 ? size : 0
            };
        }
        Span<byte> bytes = stackalloc byte[8];
        bytes.Clear();
        if (!ReadInitialMemory(rva, bytes[..size])) return null;
        ulong value = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        if (size == 8 && FindImportSlot(rva)?.DescribeInitialValue(value) is { } importValue) return importValue;
        if (pointer && ContainsImageAddress(value))
        {
            uint target = (uint)(value - ImageBase);
            string? name = ExactSymbol(target, out var kind);
            if (FindStringLiteral(target) is { } literal) return new(literal, ClientInstructionTokenKind.String, target);
            return new(resolveName?.Invoke(target) ?? name ?? $"0x{value:X}", kind, target);
        }
        string text = hexadecimal ? $"0x{value:X}" : instruction.MemorySize switch
        {
            MemorySize.Float32 => BitConverter.UInt32BitsToSingle((uint)value).ToString("R", CultureInfo.InvariantCulture),
            MemorySize.Float64 => BitConverter.UInt64BitsToDouble(value).ToString("R", CultureInfo.InvariantCulture),
            _ => value >= LargeIntegerHexThreshold ? $"0x{value:X}" : value.ToString(CultureInfo.InvariantCulture)
        };
        return new(text, ClientInstructionTokenKind.Number)
        {
            RawNumber = value, NumberByteCount = size, IsFloatingLiteral = instruction.MemorySize is MemorySize.Float32 or MemorySize.Float64
        };
    }

    private bool ReadInitialMemory(uint rva, Span<byte> destination, int? operandSize = null)
    {
        foreach (var section in sections)
        {
            long delta = (long)rva - section.VirtualAddress;
            int size = section.VirtualSize == 0 ? section.SizeOfRawData : section.VirtualSize;
            if (delta < 0 || delta + (operandSize ?? destination.Length) > size) continue;
            // PE 加载器将 VirtualSize 中超过文件数据的部分补零。
            if (delta >= section.SizeOfRawData) return true;
            int count = (int)Math.Min(destination.Length, section.SizeOfRawData - delta);
            long offset = section.PointerToRawData + delta;
            if (section.PointerToRawData <= 0 || offset + count > image.Length) return false;
            image.AsSpan((int)offset, count).CopyTo(destination);
            return true;
        }
        return false;
    }

    private static string FormatAutomaticInteger(string text, bool mask)
    {
        bool negative = text.StartsWith('-');
        if (!ulong.TryParse(text.AsSpan(negative ? 1 : 0), NumberStyles.None, CultureInfo.InvariantCulture, out ulong magnitude))
            return text;
        string sign = negative ? "-" : "";
        if (mask) return sign + "0b" + magnitude.ToString("B", CultureInfo.InvariantCulture);
        return magnitude >= LargeIntegerHexThreshold ? $"{sign}0x{magnitude:X}" : text;
    }

    private static bool IsAbsoluteMemory(in Instruction instruction) =>
        instruction.IsIPRelativeMemoryOperand ||
        instruction.MemoryBase == Register.None && instruction.MemoryIndex == Register.None;

    public bool ContainsImageAddress(ulong address)
    {
        if (address < ImageBase || address - ImageBase > uint.MaxValue) return false;
        uint rva = (uint)(address - ImageBase);
        foreach (var section in sections)
        {
            if (rva >= section.VirtualAddress && rva - section.VirtualAddress < Math.Max(section.VirtualSize, section.SizeOfRawData))
                return true;
        }
        return false;
    }

    private uint? OperandAddress(ClientFunctionInstruction row, OpKind kind, ulong value)
    {
        var instruction = row.Encoding;
        if (kind is OpKind.NearBranch16 or OpKind.NearBranch32 or OpKind.NearBranch64)
            return row.TargetRva;
        if (kind == OpKind.Memory && instruction.IsIPRelativeMemoryOperand && value == instruction.IPRelativeMemoryAddress)
            return value <= uint.MaxValue ? (uint)value : null;

        // 指令 IP 按 RVA 解码，而映像里的绝对指针是 VA。只把绝对内存地址或 PE 标明的指针立即数当地址。
        if (value < ImageBase || value - ImageBase > uint.MaxValue) return null;
        if (kind == OpKind.Memory && instruction.MemoryBase == Register.None && instruction.MemoryIndex == Register.None &&
            instruction.SegmentPrefix is not (Register.FS or Register.GS) && value == instruction.MemoryDisplacement64)
            return (uint)(value - ImageBase);
        if (kind == OpKind.Immediate64 && relocatedPointers.Contains(row.Rva + row.ConstantOffsets.ImmediateOffset))
            return (uint)(value - ImageBase);
        return null;
    }

    public string? FindVerifiedSymbolName(uint rva)
    {
        var name = ExactSymbol(rva, out _);
        return name == null || name.StartsWith("sub_", StringComparison.Ordinal) ? null : name;
    }

    public ClientInstructionToken[]? FormatImagePointer(ClientImageRow row, Func<uint, string?>? resolveName = null)
    {
        if (row.ImportInitialValue is { } import && row is { DataSymbol: { } slotName, Rva: uint slotRva })
            return [slotName with { Text = resolveName?.Invoke(slotRva) ?? slotName.Text },
                new(" ; 初值 ", ClientInstructionTokenKind.MemoryValueLabel), import];
        if (row.VirtualTable is { } table)
            return [new(resolveName?.Invoke(table.Rva) ?? row.DataSymbol?.Text ?? table.Name,
                ClientInstructionTokenKind.VirtualTableSymbol, table.Rva)];
        if (row.PointerTargetRva is not uint target) return null;

        var name = ExactSymbol(target, out var kind);
        if (name?.StartsWith("sub_", StringComparison.Ordinal) == true) name = null;
        string? alias = resolveName?.Invoke(target);
        if (row.VirtualSlot is { } slot)
            return [new(alias ?? name ?? slot.DeclaredName ?? slot.FallbackName, ClientInstructionTokenKind.FunctionSymbol, target)];

        var value = alias ?? name;
        var pointer = row.PointerString is { } text ? new ClientInstructionToken(text, ClientInstructionTokenKind.String, target) :
            new(value ?? $"0x{ImageBase + target:X}", value == null ? ClientInstructionTokenKind.Address :
                kind == ClientInstructionTokenKind.Address ? ClientInstructionTokenKind.StaticSymbol : kind, target);
        if (row.DataSymbol is { } label && row.Rva is uint location)
        {
            label = label with { Text = resolveName?.Invoke(location) ?? label.Text };
            if (label.Kind == ClientInstructionTokenKind.VirtualTableSymbol) return [label];
            return [label, new("  →  ", ClientInstructionTokenKind.Punctuation), pointer];
        }
        return row.PointerString != null ? [pointer] : [new("指针 ", ClientInstructionTokenKind.Keyword), pointer];
    }

    private string? ExactSymbol(uint rva, out ClientInstructionTokenKind kind)
    {
        kind = ClientInstructionTokenKind.FunctionSymbol;
        if (gameIdParameters.TryGetValue(rva, out var helper)) return helper.Name;
        // 目录按 RVA 有序，局部跳转只认确切的入口地址，不会被命名为所在函数。
        int low = 0, high = DirectoryFunctions.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            var entry = DirectoryFunctions[mid];
            if (entry.Rva == rva) return entry.Name;
            if (entry.Rva < rva) low = mid + 1;
            else high = mid;
        }
        kind = ClientInstructionTokenKind.Address;
        if (!signatureNames.TryGetValue(rva, out var names))
        {
            if (!importSlots.TryGetValue(rva, out var import)) return null;
            kind = ClientInstructionTokenKind.StaticSymbol;
            return import.Name;
        }
        kind = signatureSymbolKinds[rva];
        return names[0];
    }

    private HashSet<uint> ReadCodeRelocations(DirectoryEntry directory, bool executableOnly = true)
    {
        var pointers = new HashSet<uint>();
        if (directory.Size < 8 || !Map((uint)directory.RelativeVirtualAddress, false, out int offset, out int size) ||
            directory.Size > size) return pointers;
        var bytes = image.AsSpan(offset, directory.Size);
        while (bytes.Length >= 8)
        {
            uint page = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            int length = BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]);
            if (length < 8 || length > bytes.Length || (length & 1) != 0) break;
            var entries = bytes[8..length];
            bytes = bytes[length..];
            if (executableOnly && !Map(page, true, out _, out _)) continue;
            for (int i = 0; i < entries.Length; i += 2)
            {
                ushort entry = BinaryPrimitives.ReadUInt16LittleEndian(entries[i..]);
                uint position = (uint)(entry & 0xFFF);
                if (entry >> 12 == 10 && page <= uint.MaxValue - position) pointers.Add(page + position);
            }
        }
        return pointers;
    }

    public ClientInstructionToken[] FormatMachineBytes(ClientFunctionInstruction row)
    {
        var instruction = row.Encoding;
        if (instruction.IsInvalid || row.FileOffset < 0 || row.FileOffset > image.Length - instruction.Length)
        {
            string raw = row.Bytes.Replace(" ", "", StringComparison.Ordinal);
            var plain = new ClientInstructionToken[(raw.Length + 1) / 2];
            for (int i = 0; i < plain.Length; i++)
            {
                string value = raw.Substring(i * 2, Math.Min(2, raw.Length - i * 2));
                plain[i] = new(ByteSeparator(i) + value, ClientInstructionTokenKind.Text);
            }
            return plain;
        }
        var bytes = image.AsSpan((int)row.FileOffset, instruction.Length);
        var offsets = row.ConstantOffsets;
        int opcode = 0;
        while (opcode < bytes.Length && (bytes[opcode] is 0xF0 or 0xF2 or 0xF3 or 0x66 or 0x67 or
               0x2E or 0x36 or 0x3E or 0x26 or 0x64 or 0x65 ||
               instruction.CodeSize == CodeSize.Code64 && bytes[opcode] is >= 0x40 and <= 0x4F))
            opcode++;
        opcode += instruction.Encoding switch
        {
            EncodingKind.VEX when bytes[opcode] == 0xC5 => 2,
            EncodingKind.VEX or EncodingKind.XOP => 3,
            EncodingKind.EVEX or EncodingKind.MVEX => 4,
            _ => 0
        };
        var opcodeInfo = instruction.OpCode;
        int opcodeEnd = opcode + opcodeInfo.OpCodeLength;
        if (instruction.Encoding == EncodingKind.Legacy)
            opcodeEnd += opcodeInfo.Table switch { OpCodeTableKind.T0F => 1, OpCodeTableKind.T0F38 or OpCodeTableKind.T0F3A => 2, _ => 0 };
        else if (instruction.Encoding == EncodingKind.D3NOW)
            opcodeEnd = opcode + 2; // 0F 0F 后是寻址字节，最末一个字节选择具体指令。

        var tokens = new ClientInstructionToken[bytes.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            var kind = ClientInstructionTokenKind.OperandEncoding;
            if (i < opcode) kind = ClientInstructionTokenKind.Keyword;
            else if (i < opcodeEnd || instruction.Encoding == EncodingKind.D3NOW && i == bytes.Length - 1)
                kind = ClientInstructionTokenKind.Mnemonic;
            else if (i >= offsets.DisplacementOffset && i < offsets.DisplacementOffset + offsets.DisplacementSize)
                kind = OperandAddress(row, OpKind.Memory, instruction.MemoryDisplacement64).HasValue
                    ? ClientInstructionTokenKind.Address : ClientInstructionTokenKind.Number;
            else if (i >= offsets.ImmediateOffset && i < offsets.ImmediateOffset + offsets.ImmediateSize)
                kind = row.TargetRva.HasValue || offsets.ImmediateSize == 8 &&
                    OperandAddress(row, OpKind.Immediate64, instruction.Immediate64).HasValue
                    ? ClientInstructionTokenKind.Address : ClientInstructionTokenKind.Number;
            else if (i >= offsets.ImmediateOffset2 && i < offsets.ImmediateOffset2 + offsets.ImmediateSize2)
                kind = ClientInstructionTokenKind.Number;
            string hex = row.Bytes.Substring(i * 2, 2);
            tokens[i] = new(ByteSeparator(i) + hex, kind);
        }
        return tokens;

        static string ByteSeparator(int index) => index switch { 0 => "", 8 => "  ", _ => " " };
    }
}
