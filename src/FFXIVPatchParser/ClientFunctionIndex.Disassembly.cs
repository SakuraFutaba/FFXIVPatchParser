using System.Buffers.Binary;
using Iced.Intel;

namespace FFXIVPatchParser;

public sealed partial class ClientFunctionIndex
{
    private void VerifyCallSite(uint site, ClientFunctionEntry function)
    {
        if (!Map(site, true, out var offset, out var size))
            throw new InvalidDataException($"目录中的调用点 0x{site:X} 超出了可执行节。");
        var decoder = Decoder.Create(64, new ByteArrayCodeReader(image, offset, Math.Min(15, size)));
        decoder.IP = site;
        decoder.Decode(out var ins);
        if (ins.FlowControl != FlowControl.Call || NearTarget(ins) != function.Rva)
            throw new InvalidDataException($"目录中的调用点 0x{site:X} 未直接调用 {function.Name}。");
        verifiedCallSites.Add(site);
    }

    // 入口和目录逐条核实过的 RVA 都可以作为起点，例如间接跳表后的已知 case。
    private Dictionary<uint, Instruction> Decode(ClientFunctionEntry entry, CancellationToken token,
        IReadOnlyList<uint>? decompilerStarts = null, Dictionary<uint, ConstantOffsets>? constantOffsets = null)
    {
        var ranges = FunctionRanges(entry);
        if (ranges.Sum(range => (long)range.End - range.Start) > 2 * 1024 * 1024)
            throw new InvalidDataException("该展开区间超过单次函数分析的 2 MiB 上限。");
        var regions = ranges.Select(range =>
        {
            if (!TryGetBytes(range.Start, range.End, out var offset))
                throw new InvalidDataException("函数区间超出了可执行节的文件字节。");
            var size = checked((int)(range.End - range.Start));
            var reader = new ByteArrayCodeReader(image, offset, size);
            return (range, reader, decoder: Decoder.Create(64, reader), occupied: new bool[size]);
        }).ToArray();
        var pending = new Stack<uint>();
        if (decompilerStarts != null)
            foreach (var rva in decompilerStarts) pending.Push(rva);
        foreach (var range in ranges)
        {
            pending.Push(range.Start);
            foreach (var site in verifiedCallSites.GetViewBetween(range.Start, range.End - 1)) pending.Push(site);
        }
        foreach (var note in entry.Pseudocode) pending.Push(note.Rva);
        foreach (var note in entry.Annotations) pending.Push(note.Rva);
        foreach (var branch in entry.RecoveredBranchRvas) pending.Push(branch);
        pending.Push(entry.Rva);
        var decoded = new Dictionary<uint, Instruction>();
        while (pending.TryPop(out var start))
        {
            var (range, reader, decoder, occupied) = regions.FirstOrDefault(region =>
                region.range.Start <= start && start < region.range.End);
            if (reader == null) continue;
            reader.Position = (int)(start - range.Start);
            decoder.IP = start;
            while (decoder.IP < range.End)
            {
                if ((decoded.Count & 0xFF) == 0) token.ThrowIfCancellationRequested();
                var rva = (uint)decoder.IP;
                var index = (int)(rva - range.Start);
                if (occupied[index]) break;
                decoder.Decode(out var instruction);
                if (instruction.IsInvalid || instruction.NextIP > range.End ||
                    occupied.AsSpan(index, instruction.Length).Contains(true)) break;
                occupied.AsSpan(index, instruction.Length).Fill(true);
                decoded.Add(rva, instruction);
                constantOffsets?.Add(rva, decoder.GetConstantOffsets(in instruction));
                if (instruction.FlowControl is FlowControl.ConditionalBranch or FlowControl.UnconditionalBranch or FlowControl.XbeginXabortXend
                    && NearTarget(instruction) is { } branch)
                    pending.Push(branch);
                if (!FallsThrough(instruction)) break;
            }
        }
        return decoded;
    }

    private static bool FallsThrough(Instruction ins) => ins.FlowControl is FlowControl.Next
        or FlowControl.ConditionalBranch or FlowControl.Call or FlowControl.IndirectCall or FlowControl.XbeginXabortXend;

    private static uint? NearTarget(Instruction ins) =>
        ins.Op0Kind is OpKind.NearBranch16 or OpKind.NearBranch32 or OpKind.NearBranch64 && ins.NearBranchTarget <= uint.MaxValue
            ? (uint)ins.NearBranchTarget : null;

    public ClientFunctionAnalysis Analyze(ClientFunctionEntry entry, CancellationToken token = default) =>
        AnalyzeEntry(entry, token, includeCallers: true);

    public ClientFunctionAnalysis Disassemble(ClientFunctionEntry entry, CancellationToken token = default) =>
        AnalyzeEntry(entry, token, includeCallers: false);

    private ClientFunctionAnalysis AnalyzeEntry(ClientFunctionEntry entry, CancellationToken token, bool includeCallers)
    {
        var resolved = FindFunction(entry.Rva);
        if (resolved == null || resolved.Rva != entry.Rva || resolved.Name != entry.Name || resolved.EndRva != entry.EndRva)
            throw new ArgumentException("此入口不属于当前 EXE；其他构建请指定参考 RVA。", nameof(entry));
        return AnalyzeRange(resolved, token, callers: includeCallers ? null : []);
    }

    public IReadOnlyList<ClientFunctionCaller> ReadFunctionCallers(ClientFunctionEntry entry, CancellationToken token = default) =>
        FindCallers(entry, token);

    public ClientFunctionAnalysis WithDecompiledInstructions(ClientFunctionAnalysis analysis,
        IReadOnlyList<ClientDecompiledLine> lines, CancellationToken token = default)
    {
        var existing = analysis.Instructions.Select(instruction => instruction.Rva).ToHashSet();
        var missing = lines.SelectMany(line => line.Rvas.Concat(line.BlockStarts))
            .Where(rva => !existing.Contains(rva)).Distinct().ToArray();
        return missing.Length == 0 ? analysis : AnalyzeRange(analysis.Entry, token, missing, analysis.Callers);
    }

    private ClientFunctionAnalysis AnalyzeRange(ClientFunctionEntry entry, CancellationToken token,
        IReadOnlyList<uint>? decompilerStarts = null, IReadOnlyList<ClientFunctionCaller>? callers = null)
    {
        token.ThrowIfCancellationRequested();
        var offsets = new Dictionary<uint, ConstantOffsets>();
        var decoded = Decode(entry, token, decompilerStarts, offsets);
        var formatter = new IntelFormatter();
        formatter.Options.HexPrefix = "0x";
        formatter.Options.HexSuffix = "";
        formatter.Options.BranchLeadingZeros = false;
        var output = new StringOutput();
        var rows = new List<ClientFunctionInstruction>(decoded.Count);
        var flow = new List<ClientFunctionNote>();
        foreach (var (rva, ins) in decoded.OrderBy(p => p.Key))
        {
            token.ThrowIfCancellationRequested();
            Map(rva, true, out int offset, out _);
            var bytes = Convert.ToHexString(image.AsSpan(offset, ins.Length));
            formatter.Format(in ins, output);
            uint? target = NearTarget(ins);
            uint? fall = FallsThrough(ins) && decoded.ContainsKey((uint)ins.NextIP) ? (uint)ins.NextIP : null;
            rows.Add(new(rva, offset, bytes, output.ToStringAndReset(), ins.FlowControl.ToString(), target, fall)
            {
                Encoding = ins,
                ConstantOffsets = offsets[rva],
                HasLocalBranchTarget = ins.FlowControl != FlowControl.Call && target.HasValue && decoded.ContainsKey(target.Value)
            });
            string destination = target is { } address ? $"RVA 0x{address:X}" : "目标待核对";
            string next = fall is { } successor ? $"RVA 0x{successor:X}" : "区间外或无已解码后继";
            var description = ins.FlowControl switch
            {
                FlowControl.ConditionalBranch => $"条件成立时转至 {destination}，否则继续到 {next}。",
                FlowControl.UnconditionalBranch => $"直接跳转至 {destination}。",
                FlowControl.IndirectBranch => "间接跳转，目标待核对。",
                FlowControl.Call => $"直接调用 {destination}。",
                FlowControl.IndirectCall => "间接调用，目标待核对。",
                FlowControl.Return => "返回调用者。",
                FlowControl.Interrupt or FlowControl.Exception => "中断或异常控制转移。",
                _ => null
            };
            if (description != null) flow.Add(new(rva, description));
        }
        return new(entry, rows, callers ?? FindCallers(entry, token), flow);
    }

    // 先用 rel32 筛选磁盘字节，再从候选所在的已核入口或展开区间入口解码，排除数据或立即数里的 E8。
    private IReadOnlyList<ClientFunctionCaller> FindCallers(ClientFunctionEntry entry, CancellationToken token)
    {
        uint target = entry.Rva;
        var candidates = new Dictionary<uint, List<uint>>();
        foreach (var section in sections)
        {
            token.ThrowIfCancellationRequested();
            var first = unchecked((uint)section.VirtualAddress);
            if (!Map(first, true, out int offset, out int size) || size < 5) continue;
            var bytes = image.AsSpan(offset, size);
            int candidatesScanned = 0;
            for (int i = 0; i <= size - 5; i++)
            {
                var distance = bytes[i..(size - 4)].IndexOf((byte)0xE8);
                if (distance < 0) break;
                i += distance;
                if ((++candidatesScanned & 0xFFF) == 0) token.ThrowIfCancellationRequested();
                long rva = (long)first + i;
                if (rva + 5 + BinaryPrimitives.ReadInt32LittleEndian(bytes[(i + 1)..]) != target) continue;
                var caller = FindFunction((uint)rva);
                if (caller == null) continue;
                if (!candidates.TryGetValue(caller.Rva, out var sites)) candidates.Add(caller.Rva, sites = []);
                sites.Add((uint)rva);
            }
        }
        var result = new List<ClientFunctionCaller>();
        foreach (var (start, sites) in candidates)
        {
            token.ThrowIfCancellationRequested();
            var caller = FindFunction(start)!;
            var code = Decode(caller, token);
            foreach (var site in sites)
                if (code.TryGetValue(site, out var ins) && ins.FlowControl == FlowControl.Call && NearTarget(ins) == target)
                    result.Add(new(site, start, caller.Name));
        }
        // 未收录且没有展开记录的叶函数也可能包含已核实的调用点。
        foreach (var site in entry.VerifiedCallerRvas)
        {
            if (result.Any(c => c.Rva == site)) continue;
            var caller = FindFunction(site);
            result.Add(new(site, caller?.Rva ?? site, caller?.Name ?? "调用者边界待核对"));
        }
        return result.OrderBy(c => c.Rva).ToArray();
    }
}
