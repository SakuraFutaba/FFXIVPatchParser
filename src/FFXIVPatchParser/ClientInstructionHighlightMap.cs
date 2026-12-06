using Iced.Intel;

namespace FFXIVPatchParser;

public sealed class ClientInstructionHighlightMap
{
    private readonly List<(int[] Content, int[] Bytes)> groups = [];

    public (int[] ContentTokens, int[] ByteTokens) FromContent(int tokenIndex) => Collect(tokenIndex, true);
    public (int[] ContentTokens, int[] ByteTokens) FromByte(int tokenIndex) => Collect(tokenIndex, false);

    private (int[], int[]) Collect(int index, bool content)
    {
        var hits = groups.Where(g => (content ? g.Content : g.Bytes).Contains(index)).ToArray();
        return (hits.SelectMany(g => g.Content).Distinct().Order().ToArray(),
            hits.SelectMany(g => g.Bytes).Distinct().Order().ToArray());
    }

    public static ClientInstructionHighlightMap Create(ClientFunctionInstruction row,
        IReadOnlyList<ClientInstructionToken> contentTokens, IReadOnlyList<ClientInstructionToken> byteTokens)
    {
        var map = new ClientInstructionHighlightMap();
        var ins = row.Encoding;
        int[] ByKind(ClientInstructionTokenKind kind) => Enumerable.Range(0, byteTokens.Count)
            .Where(i => byteTokens[i].Kind == kind).ToArray();
        int[] Field(int offset, int size) => Enumerable.Range(offset, size).Where(i => i < byteTokens.Count).ToArray();
        var opcode = ByKind(ClientInstructionTokenKind.Mnemonic);
        var addressing = ByKind(ClientInstructionTokenKind.OperandEncoding);
        int rex = opcode.Length == 0 ? -1 : opcode[0] - 1;
        int rexBits = 0;
        if (rex >= 0 && ins.CodeSize == CodeSize.Code64 && ins.Encoding == EncodingKind.Legacy &&
            byte.TryParse(byteTokens[rex].Text.AsSpan().Trim(), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out byte prefix) && prefix is >= 0x40 and <= 0x4F)
            rexBits = prefix;
        int[] WithExtension(int[] bytes, int mask) =>
            (rexBits & mask) == 0 ? bytes : [rex, .. bytes];

        bool rexSelectsWidth = (rexBits & 8) != 0 && ins.OpCode.OperandSize == 64 &&
            !ins.OpCode.DefaultOpSize64 && !ins.OpCode.ForceOpSize64 && !ins.OpCode.IntelForceOpSize64;
        var mnemonicBytes = opcode;
        if (addressing.Length > 0 && (ins.OpCode.IsGroup || ins.OpCode.IsRmGroup))
            mnemonicBytes = [.. opcode, addressing[0]];
        if (rexSelectsWidth) mnemonicBytes = [rex, .. mnemonicBytes];
        var addressRegisters = addressing.Length > 1 ? addressing.Skip(1).Take(1).ToArray() : addressing;
        var prefixBytes = ByKind(ClientInstructionTokenKind.Keyword);
        var c = row.ConstantOffsets;
        var displacement = Field(c.DisplacementOffset, c.DisplacementSize);
        var immediate = Field(c.ImmediateOffset, c.ImmediateSize);
        var second = Field(c.ImmediateOffset2, c.ImmediateSize2);
        foreach (var field in new[] { opcode, displacement, immediate, second })
            if (field.Length > 0) map.groups.Add(([], field));

        for (int i = 0; i < contentTokens.Count; i++)
        {
            var token = contentTokens[i];
            if (token.Kind == ClientInstructionTokenKind.Mnemonic)
            {
                map.groups.Add(([i], mnemonicBytes));
                continue;
            }
            if (token.IsInstructionPrefix)
            {
                string hex = token.Text.ToLowerInvariant() switch
                {
                    "lock" => "F0", "rep" or "repe" or "repz" or "xrelease" => "F3",
                    "repne" or "repnz" or "xacquire" or "bnd" => "F2",
                    "cs" or "hnt" => "2E", "ds" or "ht" or "notrack" => "3E",
                    "ss" => "36", "es" => "26", "fs" => "64", "gs" => "65",
                    "a16" or "a32" or "a64" => "67", "o16" or "o32" => "66", _ => ""
                };
                map.groups.Add(([i], prefixBytes.Where(b =>
                    byteTokens[b].Text.Trim().Equals(hex, StringComparison.OrdinalIgnoreCase)).TakeLast(1).ToArray()));
                continue;
            }
            if (token.OperandIndex is not int op || op < 0 || op >= ins.OpCount) continue;
            var kind = ins.GetOpKind(op);
            int[] bytes = [];
            int[] content = [i];
            if (kind == OpKind.Memory)
            {
                string before = i > 0 ? contentTokens[i - 1].Text : "";
                string after = i + 1 < contentTokens.Count ? contentTokens[i + 1].Text : "";
                if (token.Kind == ClientInstructionTokenKind.Register)
                {
                    bool indexRegister = token.OperandRegister == ins.MemoryIndex;
                    if (indexRegister && token.OperandRegister == ins.MemoryBase)
                        indexRegister = contentTokens.Take(i).Any(t =>
                            t.OperandIndex == op && t.OperandRegister == ins.MemoryBase);
                    if (indexRegister || token.OperandRegister == ins.MemoryBase)
                        bytes = WithExtension(addressRegisters, indexRegister ? 2 : 1);
                }
                else if (before == "*" || after == "*") bytes = addressing.Skip(1).ToArray();
                else
                {
                    bytes = displacement;
                    if (before == "[" && after == "]") content = [i - 1, i, i + 1];
                }
            }
            else if (kind == OpKind.Register)
            {
                string form = ins.OpCode.GetOpKind(op).ToString();
                if (form.EndsWith("_opcode", StringComparison.Ordinal)) bytes = WithExtension(opcode.TakeLast(1).ToArray(), 1);
                else if (form.EndsWith("_reg", StringComparison.Ordinal) || form.EndsWith("_rm", StringComparison.Ordinal) ||
                    form.Contains("_or_mem", StringComparison.Ordinal) || form.EndsWith("_reg_mem", StringComparison.Ordinal))
                    bytes = WithExtension(addressing.Take(1).ToArray(),
                        form.EndsWith("_reg", StringComparison.Ordinal) || form.EndsWith("_reg_mem", StringComparison.Ordinal) ? 4 : 1);
                else if (form.EndsWith("_vvvv", StringComparison.Ordinal) && opcode.Length > 0)
                {
                    // VEX2 的 vvvv 位于第二字节，VEX3/XOP 位于第三字节。
                    if (ins.Encoding is EncodingKind.VEX or EncodingKind.XOP && opcode[0] >= 2)
                        bytes = [opcode[0] - 1];
                    else if (ins.Encoding is EncodingKind.EVEX or EncodingKind.MVEX && opcode[0] >= 4)
                        bytes = [opcode[0] - 2, opcode[0] - 1];
                }
                bool rexLowByte = token.OperandRegister is Register.SPL or Register.BPL or Register.SIL or Register.DIL;
                if (rexBits != 0 && (rexLowByte || rexSelectsWidth && token.OperandRegister.IsGPR64()) && !bytes.Contains(rex))
                    bytes = [rex, .. bytes];
            }
            else if (kind == OpKind.Immediate8_2nd) bytes = second;
            else if (kind is >= OpKind.Immediate8 and <= OpKind.Immediate32to64 or
                OpKind.NearBranch16 or OpKind.NearBranch32 or OpKind.NearBranch64) bytes = immediate;
            if (content.Length == 1 && token.Kind == ClientInstructionTokenKind.Number && i > 0 &&
                contentTokens[i - 1] is { Kind: ClientInstructionTokenKind.Punctuation, Text: "+" or "-" })
                content = [i - 1, i];
            map.groups.Add((content, bytes));
        }
        for (int i = 0; i < byteTokens.Count; i++)
            if (!map.groups.Any(g => g.Bytes.Contains(i))) map.groups.Add(([], [i]));
        return map;
    }
}
