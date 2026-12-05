using System.Buffers.Binary;
using System.Globalization;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Iced.Intel;

namespace FFXIVPatchParser;

public sealed record ClientSignatureResult(string Name, string Kind, string Pattern, IReadOnlyList<int> Offsets,
    bool IsPointer, string Source, int SourceLine, string Status, IReadOnlyList<uint> MatchRvas,
    IReadOnlyList<uint> CandidateTargetRvas, uint? TargetRva, string Evidence)
{
    public IReadOnlyList<int> AppliedOffsets { get; init; } = Offsets;
}

public sealed partial class ClientFunctionIndex
{
    private sealed record SignatureSpec(string Name, string Kind, string Pattern, int[] Offsets,
        bool IsPointer, string Source, int Line);
    private sealed record SignatureCatalog(string Commit, SignatureSpec[] Signatures);
    private sealed record SignatureCorrection(string Name, string Pattern, int[] OriginalOffsets, int[] AppliedOffsets,
        uint TargetRva, string Evidence);
    private sealed record CompiledPattern(byte[] Values, byte[] Mask);
    private sealed record Anchor(int Position, int PatternIndex);
    private static readonly Lazy<SignatureCatalog> SignatureDefinitions = new(() =>
    {
        using var stream = typeof(ClientFunctionIndex).Assembly.GetManifestResourceStream(
            "FFXIVPatchParser.Definitions.ClientStructs.Signatures.json") ??
            throw new InvalidDataException("缺少 ClientStructs 签名清单。");
        return JsonSerializer.Deserialize<SignatureCatalog>(stream) ??
            throw new InvalidDataException("ClientStructs 签名清单为空。");
    });
    // 清单嵌在程序集内，同一进程只保存最近两个不同 EXE 的结果，便于反复切换构建对照。
    private static readonly object SignatureCacheLock = new();
    private static readonly Queue<(string Hash, IReadOnlyList<ClientSignatureResult> Rows)> SignatureCache = new();
    private readonly Dictionary<uint, string[]> signatureNames = [];
    private readonly Dictionary<uint, ClientInstructionTokenKind> signatureSymbolKinds = [];
    private readonly Dictionary<uint, ClientFunctionEntry> signatureFunctions = [];
    private ClientFunctionEntry[] signatureLeaves = [];
    public IReadOnlyList<ClientSignatureResult> Signatures { get; }
    public string SignatureCommit => SignatureDefinitions.Value.Commit;
    public IReadOnlyList<string> FindSymbolNames(uint rva) => signatureNames.TryGetValue(rva, out var names) ? names : [];

    private IReadOnlyList<ClientSignatureResult> ScanSignatures(IReadOnlyList<SignatureCorrection> corrections, CancellationToken token)
    {
        lock (SignatureCacheLock)
            foreach (var cached in SignatureCache)
                if (cached.Hash == Sha256) return cached.Rows;

        var specs = SignatureDefinitions.Value.Signatures;
        var distinct = specs.Select(spec => spec.Pattern).Distinct(StringComparer.Ordinal).ToArray();
        var patterns = distinct.Select(CompilePattern).ToArray();
        var matches = distinct.ToDictionary(pattern => pattern, _ => new List<uint>(), StringComparer.Ordinal);
        var matchLists = distinct.Select(pattern => matches[pattern]).ToArray();
        // 与 InteropGenerator 一样只搜索 .text。使用国服本构建最少见的相邻实字节为锚，
        // 两遍顺序读取即可覆盖全部签名，重复使用的签名仅匹配一次。
        foreach (var section in sections.Where(s => s.Name == ".text"))
        {
            uint first = unchecked((uint)section.VirtualAddress);
            if (!Map(first, true, out int offset, out int size) || size == 0) continue;
            MatchSection(image.AsSpan(offset, size), first, patterns, matchLists, token);
        }
        var rows = new ClientSignatureResult[specs.Length];
        for (int i = 0; i < specs.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var spec = specs[i];
            var sites = matches[spec.Pattern];
            var result = ResolveMatches(spec, sites);
            if (result.Status == "InvalidTarget" && sites.Count == 1)
            {
                var fix = corrections.FirstOrDefault(c => c.Name == spec.Name && c.Pattern == spec.Pattern &&
                    spec.Offsets.AsSpan().SequenceEqual(c.OriginalOffsets));
                if (fix != null)
                {
                    var reviewed = ResolveMatches(spec with { Offsets = fix.AppliedOffsets }, sites);
                    if (reviewed.TargetRva == fix.TargetRva)
                        result = reviewed with { Offsets = spec.Offsets, Evidence = $"{result.Evidence} {fix.Evidence} {reviewed.Evidence}" };
                }
            }
            rows[i] = result;
        }
        lock (SignatureCacheLock)
        {
            if (!SignatureCache.Any(cached => cached.Hash == Sha256))
            {
                if (SignatureCache.Count == 2) SignatureCache.Dequeue();
                SignatureCache.Enqueue((Sha256, rows));
            }
        }
        return rows;
    }

    private static CompiledPattern CompilePattern(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var values = new byte[words.Length];
        var mask = new byte[words.Length];
        for (int i = 0; i < words.Length; i++)
        {
            if (words[i] is "?" or "??") continue;
            mask[i] = 0xff;
            values[i] = byte.Parse(words[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }
        return new(values, mask);
    }

    private static void MatchSection(ReadOnlySpan<byte> bytes, uint start, CompiledPattern[] patterns,
        List<uint>[] matches, CancellationToken token)
    {
        var frequencies = new int[65536];
        for (int i = 0; i + 1 < bytes.Length; i++)
        {
            if ((i & 0x3ffff) == 0) token.ThrowIfCancellationRequested();
            frequencies[bytes[i] | bytes[i + 1] << 8]++;
        }
        var buckets = new List<Anchor>?[frequencies.Length];
        for (int p = 0; p < patterns.Length; p++)
        {
            var pattern = patterns[p];
            int best = -1, key = -1;
            for (int i = 0; i + 1 < pattern.Mask.Length; i++)
            {
                if (pattern.Mask[i] == 0 || pattern.Mask[i + 1] == 0) continue;
                int pair = pattern.Values[i] | pattern.Values[i + 1] << 8;
                if (best >= 0 && frequencies[key] <= frequencies[pair]) continue;
                best = i;
                key = pair;
            }
            if (best < 0)
            {
                // 即使将来的短签名仅有单个固定字节，也枚举其所有匹配。
                int pos = Array.IndexOf(pattern.Mask, (byte)0xff);
                if (pos < 0) throw new InvalidDataException("签名中缺少固定位。");
                int tail = bytes.Length - pattern.Values.Length;
                for (int i = 0; i <= tail; i++)
                {
                    if ((i & 0x3ffff) == 0) token.ThrowIfCancellationRequested();
                    if (bytes[i + pos] == pattern.Values[pos] && PatternMatches(bytes[i..], pattern))
                        matches[p].Add(start + (uint)i);
                }
            }
            else
                (buckets[key] ??= []).Add(new(best, p));
        }
        for (int i = 0; i + 1 < bytes.Length; i++)
        {
            if ((i & 0x3ffff) == 0) token.ThrowIfCancellationRequested();
            var bucket = buckets[bytes[i] | bytes[i + 1] << 8];
            if (bucket == null) continue;
            foreach (var anchor in bucket)
            {
                int index = i - anchor.Position;
                var pattern = patterns[anchor.PatternIndex];
                if (index >= 0 && index <= bytes.Length - pattern.Values.Length && PatternMatches(bytes[index..], pattern))
                    matches[anchor.PatternIndex].Add(start + (uint)index);
            }
        }
    }

    private static bool PatternMatches(ReadOnlySpan<byte> bytes, CompiledPattern pattern)
    {
        for (int i = 0; i < pattern.Values.Length; i++)
            if ((bytes[i] & pattern.Mask[i]) != pattern.Values[i]) return false;
        return true;
    }

    private ClientSignatureResult ResolveMatches(SignatureSpec spec, List<uint> sites)
    {
        var targets = new SortedSet<uint>();
        string evidence = "";
        bool invalid = false;
        foreach (var site in sites)
        {
            uint target = site;
            bool valid = true;
            foreach (int displacement in spec.Offsets)
            {
                long operand = (long)target + displacement;
                if (operand < 0 || operand > uint.MaxValue ||
                    !Map((uint)operand, false, out int offset, out int remaining) || remaining < 4)
                {
                    valid = false;
                    break;
                }
                long next = operand + 4 + BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset));
                if (next < 0 || next > uint.MaxValue) { valid = false; break; }
                target = (uint)next;
            }
            if (valid)
            {
                targets.Add(target);
                valid = ValidateTarget(spec, target, out string detail);
                if (!invalid) evidence = detail;
            }
            else
                evidence = "rel32 位移超出文件映射或 RVA 范围。";
            invalid |= !valid;
        }
        string status;
        uint? resolved = null;
        if (sites.Count == 0) { status = "NoMatch"; evidence = ".text 中没有匹配。"; }
        else if (targets.Count > 1) { status = "Ambiguous"; evidence = "匹配位置指向多个不同目标。"; }
        else if (invalid) status = "InvalidTarget";
        else
        {
            status = "Resolved";
            resolved = targets.Min;
            if (sites.Count > 1) evidence = $"{sites.Count} 个匹配位置均指向同一目标。{evidence}";
        }
        return new(spec.Name, spec.Kind, spec.Pattern, spec.Offsets, spec.IsPointer, spec.Source, spec.Line,
            status, sites.ToArray(), targets.ToArray(), resolved, evidence);
    }

    private bool ValidateTarget(SignatureSpec spec, uint target, out string evidence)
    {
        if (spec.Kind == "Function")
        {
            if (!Map(target, true, out int offset, out int size))
            {
                evidence = "目标缺少可执行节字节。";
                return false;
            }
            if (FindUnwind(target) is { } range)
            {
                if (range.Start != target || unwindRoots.ContainsKey(target))
                {
                    evidence = "目标落在已有函数的展开区间内部或链式附属入口。";
                    return false;
                }
                evidence = "目标与 .pdata 主展开入口一致。";
                return true;
            }
            var decoder = Decoder.Create(64, new ByteArrayCodeReader(image, offset, Math.Min(15, size)));
            decoder.Decode(out var instruction);
            bool usable = !instruction.IsInvalid && instruction.Mnemonic is not (Mnemonic.Int3 or Mnemonic.Ud2);
            evidence = usable ? "目标在可执行节内，入口指令可解码，无独立展开记录。" : "目标入口无有效指令。";
            return usable;
        }
        if (!sections.Any(section => !section.SectionCharacteristics.HasFlag(SectionCharacteristics.MemExecute) &&
            (long)target - (uint)section.VirtualAddress >= 0 &&
            (long)target - (uint)section.VirtualAddress < (section.VirtualSize == 0 ? section.SizeOfRawData : section.VirtualSize)))
        {
            evidence = "目标未落在 PE 的数据节。";
            return false;
        }
        if (spec.Kind == "VirtualTable")
        {
            if (Map(target, false, out int offset, out int remaining) && remaining >= 8)
            {
                ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(offset));
                if (pointer >= ImageBase && pointer - ImageBase <= uint.MaxValue &&
                    Map((uint)(pointer - ImageBase), true, out _, out _))
                {
                    evidence = "虚表位于数据节，首槽指向本机可执行节。";
                    return true;
                }
            }
            evidence = "虚表首槽无法映射到本机可执行节。";
            return false;
        }
        evidence = spec.IsPointer ? "数据节内的指针存储位置，运行期对象地址另行赋值。" : "目标位于本机 PE 数据节。";
        return spec.Kind == "StaticAddress";
    }

    private void IndexSignatureNames(CancellationToken token)
    {
        var leaves = new List<ClientFunctionEntry>();
        var groups = Signatures.Where(row => row.TargetRva.HasValue)
            .GroupBy(row => row.TargetRva!.Value).OrderBy(group => group.Key).ToArray();
        for (int i = 0; i < groups.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var group = groups[i];
            uint rva = group.Key;
            var names = group.Select(row => row.Name).Distinct().Order(StringComparer.Ordinal).ToArray();
            signatureNames.Add(rva, names);
            var primary = group.First(row => row.Name == names[0]);
            signatureSymbolKinds.Add(rva, primary.Kind switch
            {
                "Function" => ClientInstructionTokenKind.FunctionSymbol,
                "VirtualTable" => ClientInstructionTokenKind.VirtualTableSymbol,
                "StaticAddress" when primary.Name.EndsWith(".Instance", StringComparison.Ordinal) ||
                    primary.Name.EndsWith(".Instances", StringComparison.Ordinal) => ClientInstructionTokenKind.InstanceSymbol,
                "StaticAddress" => ClientInstructionTokenKind.StaticSymbol,
                _ => ClientInstructionTokenKind.Address
            });
            if (group.First().Kind != "Function") continue;
            var range = FindUnwind(rva);
            Map(rva, true, out int offset, out int available);
            uint end = range.HasValue ? PrimaryRangeEnd(range.Value) : ManualRangeEnd(rva, available);
            if (!range.HasValue && i + 1 < groups.Length) end = Math.Min(end, groups[i + 1].Key);
            string evidence = $"{group.First().Evidence} ClientStructs 签名：{string.Join("、", names)}。";
            var entry = new ClientFunctionEntry(names[0], names[0], range.HasValue ? ".pdata" : "ClientStructs",
                rva, end, offset, evidence, [], []);
            if (!range.HasValue)
            {
                var decoded = Decode(entry, token);
                if (decoded.Count != 0) entry = entry with { EndRva = (uint)decoded.Values.Max(ins => ins.NextIP) };
                leaves.Add(entry);
            }
            signatureFunctions.Add(rva, entry);
        }
        signatureLeaves = leaves.ToArray();
    }

    private ClientFunctionEntry? FindSignatureLeaf(uint rva)
    {
        int lo = 0, hi = signatureLeaves.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (signatureLeaves[mid].Rva <= rva) lo = mid + 1;
            else hi = mid;
        }
        return lo > 0 && rva < signatureLeaves[lo - 1].EndRva ? signatureLeaves[lo - 1] : null;
    }
}
