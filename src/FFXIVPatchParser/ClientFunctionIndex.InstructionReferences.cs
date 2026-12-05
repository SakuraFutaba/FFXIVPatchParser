using Iced.Intel;

namespace FFXIVPatchParser;

public sealed partial class ClientFunctionIndex
{
    private sealed record GameIdParameter(uint Rva, string Name, string Kind, int Argument, string Evidence);
    private readonly Dictionary<uint, GameIdParameter> gameIdParameters = [];
    private readonly uint? classJobFieldRva;
    private static readonly Register[] ArgumentRegisters = [Register.RCX, Register.RDX, Register.R8, Register.R9];

    private void IndexGameIdParameters()
    {
        if (!CatalogMatched) return;
        foreach (var signature in Signatures)
        {
            if (signature.Kind != "Function" || signature.TargetRva is not { } rva) continue;
            foreach (var reference in ClientCallArgument.Verified)
                if (reference.Matches(signature.Name))
                    gameIdParameters.TryAdd(rva, new(rva, signature.Name, reference.Kind, reference.Position,
                        "按当前客户端命中的 FFCS 函数签名和参数声明识别。"));
        }
    }

    public IReadOnlyList<ClientFunctionAnnotation> ReadInstructionReferences(ClientFunctionAnalysis analysis,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var curated = analysis.Entry.Annotations;
        var rows = analysis.Instructions;
        if (rows.Count == 0 || gameIdParameters.Count == 0 && classJobFieldRva == null) return curated;
        var result = new Dictionary<(uint Rva, string Kind, uint Id), ClientFunctionAnnotation>();
        foreach (var note in curated) result.TryAdd((note.Rva, note.Kind, note.Id), note);
        if (classJobFieldRva is uint field)
        {
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                var instruction = row.Encoding;
                if (instruction.Mnemonic != Mnemonic.Cmp || instruction.Op0Kind != OpKind.Memory ||
                    !instruction.IsIPRelativeMemoryOperand || instruction.IPRelativeMemoryAddress != field ||
                    instruction.Op1Kind != OpKind.Immediate8 || instruction.GetImmediate(1) is not (> 0 and < 128)) continue;
                uint id = (uint)instruction.GetImmediate(1);
                result.TryAdd((row.Rva, "ClassJob", id), new(row.Rva, "ClassJob", id,
                    $"指令直接比较 JobGaugeManager.Instance.ClassJobId（RVA 0x{field:X}）与此职业 ID。"));
            }
        }

        // 未解出的间接跳转可能在立即数赋值之后汇入同一调用点。
        if (gameIdParameters.Count == 0 || rows.Any(row => row.Flow == nameof(FlowControl.IndirectBranch)))
            return result.Values.OrderBy(note => note.Rva).ToArray();
        var calls = new List<(int Index, GameIdParameter Parameter)>();
        var starts = new HashSet<uint> { analysis.Entry.Rva };
        for (int i = 0; i < rows.Count; i++)
        {
            if ((i & 255) == 0) token.ThrowIfCancellationRequested();
            var row = rows[i];
            if (row.TargetRva is not { } target) continue;
            starts.Add(target);
            if (row.Flow == nameof(FlowControl.Call) && gameIdParameters.TryGetValue(target, out var parameter))
                calls.Add((i, parameter));
        }
        var info = new InstructionInfoFactory();
        foreach (var (call, parameter) in calls)
        {
            var register = ArgumentRegisters[parameter.Argument - 1];
            for (int i = call - 1; i >= 0; i--)
            {
                token.ThrowIfCancellationRequested();
                var row = rows[i];
                var next = rows[i + 1].Rva;
                if (starts.Contains(next) || row.FallThroughRva != next || row.Flow != nameof(FlowControl.Next))
                    break;
                var instruction = row.Encoding;
                if (!WritesRegister(info, instruction, register)) continue;

                // 32 位或 64 位 MOV 完整定义参数的低 32 位；部分写、条件写和内存读取均无法证明 ID。
                var dest = instruction.Op0Register;
                if (instruction.Mnemonic != Mnemonic.Mov || instruction.Op0Kind != OpKind.Register ||
                    !(dest.IsGPR32() || dest.IsGPR64()) || dest.GetFullRegister() != register) break;
                if (instruction.Op1Kind == OpKind.Register)
                {
                    register = instruction.Op1Register.GetFullRegister();
                    continue;
                }
                if (instruction.Op1Kind is OpKind.Immediate32 or OpKind.Immediate32to64 or OpKind.Immediate64 &&
                    instruction.GetImmediate(1) is > 0 and <= uint.MaxValue)
                {
                    uint id = (uint)instruction.GetImmediate(1);
                    var evidence = $"RVA 0x{rows[call].Rva:X} 直接调用 {parameter.Name}（0x{parameter.Rva:X}），" +
                        $"第 {parameter.Argument} 个参数来自此处。{parameter.Evidence}";
                    result.TryAdd((row.Rva, parameter.Kind, id), new(row.Rva, parameter.Kind, id, evidence));
                }
                break;
            }
        }
        return result.Values.OrderBy(note => note.Rva).ToArray();
    }

    private static bool WritesRegister(InstructionInfoFactory factory, in Instruction instruction, Register register)
    {
        foreach (var used in factory.GetInfo(in instruction, InstructionInfoOptions.NoMemoryUsage).GetUsedRegisters())
            if (used.Register.GetFullRegister() == register &&
                used.Access is OpAccess.Write or OpAccess.CondWrite or OpAccess.ReadWrite or OpAccess.ReadCondWrite)
                return true;
        return false;
    }
}
