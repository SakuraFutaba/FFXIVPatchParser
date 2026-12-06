using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using Iced.Intel;

namespace FFXIVPatchParser;

public sealed partial class ClientFunctionIndex
{
    private sealed record SymbolInput(ClientSymbolSourceEntry Source, uint Rva, string Kind);
    private readonly record struct SymbolMatch(uint Rva, string Evidence);
    private readonly record struct BodyFingerprint(int Length, ulong Hash);
    private readonly record struct SymbolReference(uint Target, byte Offset, byte Next, string Kind);

    public ClientSymbolCatalog TransferSymbols(ClientFunctionIndex source, ClientSymbolSource catalog,
        CancellationToken token = default)
    {
        var input = catalog.Entries.Select(item =>
        {
            bool method = item.Kind == "VirtualMethod";
            uint rva = method ? source.ReadVirtualSlot(item.Rva, item.Slot.GetValueOrDefault(-1)) ?? 0 : item.Rva;
            string kind = method ? "Function" : item.Kind;
            if (rva != 0 && (kind == "Constant" || kind == "Function" && !source.Map(rva, true, out _, out _)))
                kind = source.IsWritableSymbol(rva) ? "Global" : "Constant";
            return new SymbolInput(item, rva, kind);
        }).ToArray();
        var bySource = input.Where(item => item.Rva != 0).GroupBy(item => item.Rva)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var sourceDirectory = source.DirectoryFunctions.ToDictionary(entry => entry.Rva);
        var targetNames = ReadIndependentSymbolNames();
        var sourceNames = source.ReadIndependentSymbolNames();
        var accepted = new Dictionary<uint, SymbolMatch>();
        var reverse = new Dictionary<uint, uint>();
        var candidates = new Dictionary<uint, HashSet<uint>>();
        var sourceBodies = new Dictionary<uint, BodyFingerprint?>();
        uint[] tables = bySource.Where(pair => pair.Value.Any(item => item.Kind == "VirtualTable"))
            .Select(pair => pair.Key).Order().ToArray();

        foreach (var (sourceRva, list) in bySource)
        {
            uint[] shared = list.SelectMany(item => targetNames.GetValueOrDefault(NormalizeSymbolName(item.Source.Name)) ?? [])
                .Where(rva => list.Any(item => IsSymbolTarget(rva, item.Kind))).Distinct().ToArray();
            foreach (uint match in shared) Suggest(sourceRva, match);
            if (shared.Length == 1) Accept(sourceRva, shared[0], "同名的 FFCS 签名或人工核对入口");
        }

        // 检查上游坐标系。构建号一样时，仍需验证来源文件中的独立签名锚点。
        var sourceChecks = input.Where(item => item.Rva != 0 && sourceNames.ContainsKey(NormalizeSymbolName(item.Source.Name)))
            .GroupBy(item => item.Rva).Select(group => group.ToArray()).ToArray();
        int sourceHits = sourceChecks.Count(group => group.Any(item =>
            sourceNames[NormalizeSymbolName(item.Source.Name)].Contains(item.Rva)));
        if (sourceHits < 25 || sourceHits * 100 < sourceChecks.Length * 60)
            throw new InvalidDataException($"来源 EXE 与 data.yml 的独立同名坐标仅匹配 {sourceHits}/{sourceChecks.Length} 个，无法确定数据所属构建。");

        var sourceFingerprints = new Dictionary<BodyFingerprint, List<uint>>();
        foreach (uint rva in bySource.Where(pair => pair.Value.Any(item => item.Kind == "Function")).Select(pair => pair.Key))
        {
            if (SourceBody(rva) is not { Length: >= 16 } fingerprint) continue;
            if (!sourceFingerprints.TryGetValue(fingerprint, out var group)) sourceFingerprints.Add(fingerprint, group = []);
            group.Add(rva);
        }
        var targetFingerprints = FindFunctionFingerprints(sourceFingerprints.Keys.ToHashSet(), token);
        foreach (var (fingerprint, group) in sourceFingerprints)
        {
            token.ThrowIfCancellationRequested();
            var hits = targetFingerprints.GetValueOrDefault(fingerprint) ?? [];
            if (hits.Count <= 32)
                foreach (uint origin in group)
                    foreach (uint possible in hits) Suggest(origin, possible);
            if (group.Count == 1 && hits.Count == 1) Accept(group[0], hits[0], "唯一完整函数指纹（屏蔽地址字段）");
        }
        foreach (var (origin, items) in bySource)
        {
            token.ThrowIfCancellationRequested();
            if (accepted.ContainsKey(origin) || !items.Any(item => item.Kind is "Constant" or "Global")) continue;
            if (FindInvariantData(source, origin) is uint match && items.Any(item => IsSymbolTarget(match, item.Kind)))
            {
                Suggest(origin, match);
                Accept(origin, match, "来源和目标同名节中唯一吻合的 64 字节常量数据");
            }
        }

        var processed = new HashSet<uint>();
        var votes = new Dictionary<uint, Dictionary<uint, HashSet<uint>>>();
        bool scannedReferencePatterns = false;
        for (int round = 0; ; round++)
        {
            token.ThrowIfCancellationRequested();
            int count = accepted.Count;
            var functionAnchors = accepted.Where(pair => sourceDirectory.ContainsKey(pair.Key) ||
                bySource.GetValueOrDefault(pair.Key)?.Any(item => item.Kind == "Function") == true).OrderBy(pair => pair.Key).ToArray();
            foreach (var (origin, match) in functionAnchors)
            {
                if (!processed.Add(origin) || SourceBody(origin) is not { } body ||
                    Fingerprint(match.Rva, body.Length) != body) continue;
                var right = ReadBodyReferences(match.Rva, body.Length).ToDictionary(reference => reference.Site, reference => reference.Reference);
                foreach (var (site, edge) in source.ReadBodyReferences(origin, body.Length))
                {
                    if (!right.TryGetValue(match.Rva + site - origin, out var other) || edge.Kind != other.Kind ||
                        !bySource.TryGetValue(edge.Target, out var items) || !items.Any(item => IsSymbolTarget(other.Target, item.Kind))) continue;
                    Suggest(edge.Target, other.Target);
                    AddReferenceVote(edge.Target, other.Target, origin);
                }
            }

            foreach (var (rva, possibilities) in votes)
            {
                if (accepted.ContainsKey(rva) || possibilities.Count != 1) continue;
                var (target, witnesses) = possibilities.First();
                if (witnesses.Count >= 2)
                    Accept(rva, target, $"{witnesses.Count} 个已匹配函数的对应交叉引用（第 {round + 1} 轮）");
                else if (bySource[rva].Any(item => item.Kind == "Function") && SourceBody(rva) is { Length: >= 8 } body &&
                    Fingerprint(target, body.Length) == body)
                    Accept(rva, target, "已匹配函数中的对应分支或调用，且函数指纹相同");
            }

            // 同一段中紧邻且同偏移的两个稳定锚点，可以提出额外候选；函数体或虚表槽仍需吻合。
            var anchors = accepted.OrderBy(pair => pair.Key).ToArray();
            var neighbors = new Dictionary<uint, uint>();
            int after = 0;
            foreach (uint origin in bySource.Keys.Order())
            {
                while (after < anchors.Length && anchors[after].Key <= origin) after++;
                if (accepted.ContainsKey(origin) || after == 0 || after == anchors.Length) continue;
                var left = anchors[after - 1]; var right = anchors[after];
                if (right.Key - left.Key > 0x40000 || left.Value.Rva >= right.Value.Rva ||
                    (long)left.Value.Rva - left.Key != (long)right.Value.Rva - right.Key ||
                    source.SymbolSection(left.Key) != source.SymbolSection(origin) || source.SymbolSection(right.Key) != source.SymbolSection(origin)) continue;
                uint possible = left.Value.Rva + (origin - left.Key);
                if (!bySource[origin].Any(item => IsSymbolTarget(possible, item.Kind))) continue;
                Suggest(origin, possible);
                neighbors.Add(origin, possible);
                if (bySource[origin].Any(item => item.Kind == "Function") && SourceBody(origin) is { Length: >= 5 } body &&
                    Fingerprint(possible, body.Length) == body)
                    Accept(origin, possible, "相邻锚点的顺序和偏移一致，入口指纹相同");
                else if (bySource[origin].Any(item => item.Kind == "Function") &&
                    sourceDirectory.TryGetValue(origin, out var originEntry) && TargetRangeLength(possible) == originEntry.EndRva - origin &&
                    HasSameFunctionShape(source, origin, possible, (int)(originEntry.EndRva - origin)))
                    Accept(origin, possible, "相邻锚点的顺序和偏移一致，函数长度、指令结构和内部跳转相同");
                else if (SymbolSection(possible) == source.SymbolSection(origin) &&
                    votes.GetValueOrDefault(origin) is { Count: 1 } refs && refs.ContainsKey(possible))
                    Accept(origin, possible, "相邻锚点的顺序和偏移与对应交叉引用一致");
            }

            var tableVotes = new Dictionary<uint, Dictionary<uint, HashSet<uint>>>();
            var tableAnchors = tables.Where(accepted.ContainsKey).ToArray();
            int followingTable = 0;
            for (int table = 0; table < tables.Length; table++)
            {
                uint origin = tables[table];
                while (followingTable < tableAnchors.Length && tableAnchors[followingTable] <= origin) followingTable++;
                int limit = table + 1 < tables.Length ? (int)Math.Min(128u, (tables[table + 1] - origin) / 8) : 128;
                var slots = source.ReadVirtualTableSlots(origin, limit);
                var known = slots.Where(slot => accepted.ContainsKey(slot.FunctionRva))
                    .Select(slot => (slot.Index, accepted[slot.FunctionRva].Rva)).ToArray();
                if (!accepted.ContainsKey(origin) && followingTable > 0 && followingTable < tableAnchors.Length)
                {
                    uint left = tableAnchors[followingTable - 1], right = tableAnchors[followingTable];
                    uint targetLeft = accepted[left].Rva, targetRight = accepted[right].Rva;
                    if (right - left <= 0x40000 && targetRight > targetLeft && targetRight - targetLeft == right - left)
                    {
                        uint address = targetLeft + origin - left;
                        if (SymbolSection(address) == ".rdata")
                        {
                            var sourceShape = source.ReadVirtualTableSlots(origin, 512);
                            var targetShape = ReadVirtualTableSlots(address, 512);
                            if (HaveSameSlotShape(sourceShape, targetShape, accepted))
                            {
                                Suggest(origin, address);
                                Accept(origin, address, $"两侧虚表位移一致，{sourceShape.Length} 个槽的别名关系和已定位槽吻合");
                            }
                        }
                    }
                    if (!accepted.ContainsKey(origin) && targetRight > targetLeft && targetRight - targetLeft <= 0x8000)
                    {
                        var prefix = source.ReadVirtualTableSlots(origin, Math.Min(limit, 16));
                        var exactCallees = new HashSet<uint>();
                        uint address = 0;
                        if (prefix.Length > 0)
                            for (uint possible = targetLeft + 8; possible < targetRight; possible += 8)
                            {
                                if (reverse.ContainsKey(possible)) continue;
                                var targetPrefix = ReadVirtualTableSlots(possible, prefix.Length);
                                if (!HaveSameSlotShape(prefix, targetPrefix, accepted)) continue;
                                exactCallees.Clear();
                                for (int i = 0; i < prefix.Length; i++)
                                {
                                    uint from = prefix[i].FunctionRva, to = targetPrefix[i].FunctionRva;
                                    if ((accepted.TryGetValue(from, out var match) && match.Rva == to) ||
                                        SameEntryBytes(source, from, to, 24)) exactCallees.Add(from);
                                }
                                if (exactCallees.Count < 2 || !prefix.Where((slot, i) =>
                                        SameEntryBytes(source, slot.FunctionRva, targetPrefix[i].FunctionRva, 24)).Any()) continue;
                                Suggest(origin, possible);
                                if (address != 0) { address = 0; break; }
                                address = possible;
                            }
                        if (address != 0)
                            Accept(origin, address, "两侧已确认虚表之间唯一匹配，槽的复用关系及至少两个不同函数入口吻合");
                    }
                }
                if (!accepted.TryGetValue(origin, out var mappedTable) && known.Length > 0)
                {
                    uint[] possible = FindVirtualTables(known, token);
                    foreach (uint address in possible) Suggest(origin, address);
                    bool hasIndependentLocation = possible.Length == 1 &&
                        (neighbors.GetValueOrDefault(origin) == possible[0] ||
                         votes.GetValueOrDefault(origin) is { Count: 1 } refs && refs.ContainsKey(possible[0]));
                    if (possible.Length == 1 && (known.Select(slot => slot.Rva).Distinct().Take(2).Count() == 2 ||
                        hasIndependentLocation))
                        Accept(origin, possible[0], $"虚表中 {known.Length} 个已确认的函数槽与跨构建证据一致");
                }
                if (!accepted.TryGetValue(origin, out mappedTable) || known.Length == 0 ||
                    !known.All(slot => ReadVirtualSlot(mappedTable.Rva, slot.Index) == slot.Rva)) continue;
                foreach (var slot in slots)
                {
                    uint function = slot.FunctionRva;
                    if (accepted.ContainsKey(function) || !bySource.TryGetValue(function, out var labels) ||
                        !labels.Any(label => label.Kind == "Function") ||
                        ReadVirtualSlot(mappedTable.Rva, slot.Index) is not uint target || !IsSymbolTarget(target, "Function")) continue;
                    Suggest(function, target);
                    if (!tableVotes.TryGetValue(function, out var options)) tableVotes.Add(function, options = []);
                    if (!options.TryGetValue(target, out var witnesses)) options.Add(target, witnesses = []);
                    witnesses.Add(origin);
                }
            }
            foreach (var (origin, options) in tableVotes)
            {
                if (options.Count != 1) continue;
                var (target, witnesses) = options.First();
                if (SourceBody(origin) is { Length: >= 5 } body && Fingerprint(target, body.Length) == body)
                    Accept(origin, target, "已核对虚表中的同一函数槽，且函数指纹相同");
                else if (witnesses.Count >= 2 && votes.GetValueOrDefault(origin) is { Count: 1 } refs && refs.ContainsKey(target))
                    Accept(origin, target, "多个已匹配虚表的对应槽与代码交叉引用一致");
            }
            if (accepted.Count != count) continue;
            if (scannedReferencePatterns) break;
            scannedReferencePatterns = true;
            var prefixes = bySource.Where(pair => !accepted.ContainsKey(pair.Key) && pair.Value.Any(item => item.Kind == "Function"))
                .Select(pair => (Origin: pair.Key, Pattern: source.MakeSymbolPattern(pair.Key,
                    sourceDirectory.GetValueOrDefault(pair.Key) is { Rva: > 0 } fn ? (int)Math.Min(128u, fn.EndRva - pair.Key) : 128, null)))
                .Where(item => item.Pattern != null && item.Pattern.Pattern.Split(' ').Count(part => part != "??") >= 16)
                .Select(item => (item.Origin, Pattern: item.Pattern!)).ToArray();
            var verifiedPrefixes = source.MatchSymbolPatterns(prefixes.Select(item => item.Pattern), token);
            var validatedPrefixes = prefixes.Where(item => verifiedPrefixes[item.Pattern] is [uint hit] && hit == item.Origin).ToArray();
            var targetPrefixes = MatchSymbolPatterns(validatedPrefixes.Select(item => item.Pattern), token);
            foreach (var item in validatedPrefixes)
                if (targetPrefixes[item.Pattern] is [uint hit] && IsSymbolTarget(hit, "Function"))
                {
                    Suggest(item.Origin, hit);
                    Accept(item.Origin, hit, "两份 EXE 中唯一吻合的函数入口前缀（屏蔽地址字段）");
                }
            var unresolved = bySource.Keys.Where(rva => !accepted.ContainsKey(rva)).ToHashSet();
            var references = source.ReadSymbolCrossReferences(unresolved, [], token);
            var referencePatterns = references.SelectMany(pair => pair.Value
                .Where(site => site.Kind != "Pointer" && site.FunctionRva != 0).DistinctBy(site => site.FunctionRva).Take(8)
                .Select(site => (Origin: pair.Key, Caller: site.FunctionRva, Pattern: source.MakeSymbolPattern(site.SiteRva, 36, pair.Key))))
                .Where(item => item.Pattern != null).Select(item => (item.Origin, item.Caller, Pattern: item.Pattern!)).ToArray();
            var sourcePatternHits = source.MatchSymbolPatterns(referencePatterns.Select(item => item.Pattern), token);
            var validatedPatterns = referencePatterns.Where(item => sourcePatternHits[item.Pattern] is [uint hit] && hit == item.Origin).ToArray();
            var targetPatternHits = MatchSymbolPatterns(validatedPatterns.Select(item => item.Pattern), token);
            foreach (var item in validatedPatterns)
            {
                if (targetPatternHits[item.Pattern] is not [uint hit] || !bySource[item.Origin].Any(label => IsSymbolTarget(hit, label.Kind))) continue;
                Suggest(item.Origin, hit);
                AddReferenceVote(item.Origin, hit, item.Caller);
            }
        }

        var symbols = input.Select(item =>
        {
            bool resolved = accepted.TryGetValue(item.Rva, out var match) && IsSymbolTarget(match.Rva, item.Kind);
            var options = candidates.GetValueOrDefault(item.Rva)?.Order().Take(32).ToArray() ?? [];
            return new ClientTransferredSymbol(item.Source.Name, item.Kind, item.Rva != 0 ? item.Rva : item.Source.Rva,
                resolved ? match.Rva : null, resolved ? match.Evidence : item.Rva == 0 ? "来源未提供实体地址" :
                    options.Length == 0 ? "尚无可独立核验的候选" : "候选缺少独立证据或存在冲突", options);
        }).ToArray();
        return CreateSymbolCatalog(catalog.Build, catalog.Commit, source.Sha256, symbols, token);

        BodyFingerprint? SourceBody(uint rva)
        {
            if (sourceBodies.TryGetValue(rva, out var body)) return body;
            int length = sourceDirectory.TryGetValue(rva, out var entry) ? checked((int)(entry.EndRva - rva)) : source.FindLeafBodyLength(rva);
            return sourceBodies[rva] = source.Fingerprint(rva, length);
        }

        void Suggest(uint origin, uint target)
        {
            if (!candidates.TryGetValue(origin, out var options)) candidates.Add(origin, options = []);
            options.Add(target);
        }

        void AddReferenceVote(uint origin, uint target, uint caller)
        {
            if (!votes.TryGetValue(origin, out var targets)) votes.Add(origin, targets = []);
            if (!targets.TryGetValue(target, out var callers)) targets.Add(target, callers = []);
            callers.Add(caller);
        }

        void Accept(uint origin, uint target, string evidence)
        {
            if (accepted.ContainsKey(origin) || reverse.ContainsKey(target)) return;
            accepted.Add(origin, new(target, evidence));
            reverse.Add(target, origin);
        }

        uint TargetRangeLength(uint rva) =>
            FindUnwind(rva) is { } span && span.Start == rva ? PrimaryRangeEnd(span) - rva : 0;
    }

    private Dictionary<string, uint[]> ReadIndependentSymbolNames() => Signatures.Where(match => match.TargetRva.HasValue)
        .Select(match => (match.Name, Rva: match.TargetRva!.Value)).Concat(Functions.Select(entry => (entry.Name, entry.Rva)))
        .GroupBy(entry => NormalizeSymbolName(entry.Name), StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.Select(entry => entry.Rva).Distinct().ToArray(), StringComparer.Ordinal);

    private static string NormalizeSymbolName(string name)
    {
        name = name.Replace("::", ".", StringComparison.Ordinal);
        if (name.StartsWith("FFXIV.", StringComparison.Ordinal)) name = name[6..];
        return name.EndsWith(".InstancePointer", StringComparison.Ordinal) ? name[..^7] : name;
    }

    private string? SymbolSection(uint rva) => sections.FirstOrDefault(section => (long)rva - section.VirtualAddress >= 0 &&
        (long)rva - section.VirtualAddress < Math.Max(section.VirtualSize, section.SizeOfRawData)).Name;

    private bool IsWritableSymbol(uint rva) => sections.Any(section => section.SectionCharacteristics.HasFlag(SectionCharacteristics.MemWrite) &&
        (long)rva - section.VirtualAddress >= 0 && (long)rva - section.VirtualAddress < Math.Max(section.VirtualSize, section.SizeOfRawData));

    private bool IsSymbolTarget(uint rva, string kind) => kind switch
    {
        "Function" => Map(rva, true, out _, out _) && (FindUnwind(rva) is not { } range || range.Start == rva),
        "VirtualTable" => (rva & 7) == 0 && ReadVirtualSlot(rva, 0) != null,
        _ => !Map(rva, true, out _, out _) && SymbolSection(rva) != null
    };

    private uint? ReadVirtualSlot(uint rva, int slot)
    {
        long entry = (long)rva + slot * 8L;
        if (rva == 0 || slot < 0 || entry > uint.MaxValue || !Map((uint)entry, false, out int offset, out int remaining) || remaining < 8)
            return null;
        ulong va = BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(offset));
        return va >= ImageBase && va - ImageBase <= uint.MaxValue && Map((uint)(va - ImageBase), true, out _, out _)
            ? (uint)(va - ImageBase) : null;
    }

    private ClientSymbolVirtualSlot[] ReadVirtualTableSlots(uint rva, int maximum = 64)
    {
        var slots = new List<ClientSymbolVirtualSlot>();
        for (int i = 0; i < maximum && ReadVirtualSlot(rva, i) is uint entry; i++) slots.Add(new(i, entry));
        return slots.ToArray();
    }

    private static bool HaveSameSlotShape(ClientSymbolVirtualSlot[] source, ClientSymbolVirtualSlot[] target,
        Dictionary<uint, SymbolMatch> matches)
    {
        if (source.Length == 0 || source.Length >= 512 || source.Length != target.Length) return false;
        var forward = new Dictionary<uint, uint>();
        var backward = new Dictionary<uint, uint>();
        for (int i = 0; i < source.Length; i++)
        {
            uint before = source[i].FunctionRva, after = target[i].FunctionRva;
            if (matches.TryGetValue(before, out var known) && known.Rva != after ||
                !forward.TryAdd(before, after) && forward[before] != after ||
                !backward.TryAdd(after, before) && backward[after] != before) return false;
        }
        return true;
    }

    private bool SameEntryBytes(ClientFunctionIndex source, uint before, uint after, int size) =>
        source.Map(before, true, out int beforeOffset, out int beforeLength) && beforeLength >= size &&
        Map(after, true, out int afterOffset, out int afterLength) && afterLength >= size &&
        source.image.AsSpan(beforeOffset, size).SequenceEqual(image.AsSpan(afterOffset, size));

    private uint? FindInvariantData(ClientFunctionIndex source, uint rva)
    {
        const int size = 64;
        string? section = source.SymbolSection(rva);
        if (section == null || source.Map(rva, true, out _, out _) ||
            !source.Map(rva, false, out int raw, out int available) || available < size) return null;
        var pattern = source.image.AsSpan(raw, size);
        Span<bool> observed = stackalloc bool[256];
        observed.Clear();
        int distinct = 0;
        foreach (byte value in pattern)
            if (!observed[value]) { distinct++; observed[value] = true; }
        if (distinct < 12 || !source.TryGetSymbolSectionBytes(section, out uint sourceStart, out int sourceOffset, out int sourceSize) ||
            !TryGetSymbolSectionBytes(section, out uint targetStart, out int targetOffset, out int targetSize)) return null;
        var left = source.image.AsSpan(sourceOffset, sourceSize);
        var right = image.AsSpan(targetOffset, targetSize);
        int sourceHit = UniqueDataOffset(left, pattern);
        int targetHit = UniqueDataOffset(right, pattern);
        return sourceHit >= 0 && sourceStart + (uint)sourceHit == rva && targetHit >= 0 ? targetStart + (uint)targetHit : null;
    }

    private bool TryGetSymbolSectionBytes(string name, out uint start, out int offset, out int length)
    {
        var section = sections.FirstOrDefault(section => section.Name == name);
        start = (uint)section.VirtualAddress;
        offset = length = 0;
        return section.Name != null && !section.SectionCharacteristics.HasFlag(SectionCharacteristics.MemExecute) &&
            Map(start, false, out offset, out length);
    }

    private static int UniqueDataOffset(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> pattern)
    {
        int offset = bytes.IndexOf(pattern);
        return offset >= 0 && bytes[(offset + 1)..].IndexOf(pattern) < 0 ? offset : -1;
    }

    private bool HasSameFunctionShape(ClientFunctionIndex source, uint before, uint after, int size)
    {
        if (size is < 32 or > 65536 || !source.Map(before, true, out int beforeOffset, out int beforeRemaining) ||
            beforeRemaining < size || !Map(after, true, out int afterOffset, out int afterRemaining) || afterRemaining < size)
            return false;
        var left = new ByteArrayCodeReader(source.image, beforeOffset, size);
        var right = new ByteArrayCodeReader(image, afterOffset, size);
        var oldCode = Decoder.Create(64, left); oldCode.IP = before;
        var newCode = Decoder.Create(64, right); newCode.IP = after;
        var opcodes = new HashSet<Code>();
        int length = 0;
        while (left.CanReadByte && right.CanReadByte)
        {
            oldCode.Decode(out var a);
            newCode.Decode(out var b);
            if (a.IsInvalid || a.Code != b.Code || a.Length != b.Length ||
                a.MemoryBase != b.MemoryBase || a.MemoryIndex != b.MemoryIndex || a.MemoryIndexScale != b.MemoryIndexScale ||
                (!a.IsIPRelativeMemoryOperand && a.MemoryDisplacement64 != b.MemoryDisplacement64)) return false;
            for (int operand = 0; operand < a.OpCount; operand++)
                if (a.GetOpKind(operand) != b.GetOpKind(operand) || a.GetOpRegister(operand) != b.GetOpRegister(operand)) return false;
            var oldTarget = NearTarget(a);
            var newTarget = NearTarget(b);
            uint? internalOld = oldTarget is uint old && old >= before && old - before < size ? old - before : null;
            uint? internalNew = newTarget is uint target && target >= after && target - after < size ? target - after : null;
            if (internalOld != internalNew) return false;
            length++;
            opcodes.Add(a.Code);
        }
        return !left.CanReadByte && !right.CanReadByte && length >= 12 && opcodes.Count >= 5;
    }

    private uint[] FindVirtualTables((int Index, uint Rva)[] known, CancellationToken token)
    {
        var references = ReadStaticFunctionPointers(token);
        var rare = known.MinBy(slot => references.GetValueOrDefault(slot.Rva)?.Count ?? 0);
        if (!references.TryGetValue(rare.Rva, out var sites)) return [];
        uint offset = (uint)rare.Index * 8;
        return sites.Where(site => site >= offset).Select(site => site - offset)
            .Where(address => SymbolSection(address) == ".rdata" &&
                known.All(slot => ReadVirtualSlot(address, slot.Index) == slot.Rva))
            .Take(33).ToArray();
    }

    private Dictionary<uint, List<uint>>? staticFunctionPointers;
    private Dictionary<uint, List<uint>> ReadStaticFunctionPointers(CancellationToken token)
    {
        if (staticFunctionPointers != null) return staticFunctionPointers;
        var result = new Dictionary<uint, List<uint>>();
        foreach (var section in sections.Where(item => item.Name == ".rdata"))
        {
            uint start = (uint)section.VirtualAddress;
            if (!Map(start, false, out int offset, out int remaining)) continue;
            for (int i = 0; i <= remaining - 8; i += 8)
            {
                if ((i & 0xFFFF) == 0) token.ThrowIfCancellationRequested();
                ulong va = BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(offset + i));
                if (va < ImageBase || va - ImageBase > uint.MaxValue || !Map((uint)(va - ImageBase), true, out _, out _)) continue;
                uint target = (uint)(va - ImageBase);
                if (!result.TryGetValue(target, out var pointers)) result.Add(target, pointers = []);
                pointers.Add(start + (uint)i);
            }
        }
        return staticFunctionPointers = result;
    }

    private Dictionary<BodyFingerprint, List<uint>> FindFunctionFingerprints(HashSet<BodyFingerprint> sought,
        CancellationToken token)
    {
        var lengths = sought.Select(body => body.Length).ToHashSet();
        var result = new Dictionary<BodyFingerprint, List<uint>>();
        foreach (var entry in DirectoryFunctions)
        {
            token.ThrowIfCancellationRequested();
            int length = checked((int)(entry.EndRva - entry.Rva));
            if (!lengths.Contains(length) || Fingerprint(entry.Rva, length) is not { } body || !sought.Contains(body)) continue;
            if (!result.TryGetValue(body, out var group)) result.Add(body, group = []);
            group.Add(entry.Rva);
        }
        if (!lengths.Any(length => length <= 128)) return result;
        var leafTargets = ReadStaticFunctionPointers(token).Keys.ToHashSet();
        foreach (var (_, _, _, instruction) in BuildImageListing(token).EnumerateInstructions(0, false, token))
            if (instruction.FlowControl == FlowControl.Call && NearTarget(instruction) is uint target)
                leafTargets.Add(target);
        var namedStarts = DirectoryFunctions.Select(entry => entry.Rva).ToHashSet();
        foreach (uint rva in leafTargets)
        {
            token.ThrowIfCancellationRequested();
            if (namedStarts.Contains(rva) || FindUnwind(rva) != null) continue;
            int length = FindLeafBodyLength(rva);
            if (!lengths.Contains(length) || Fingerprint(rva, length) is not { } body || !sought.Contains(body)) continue;
            if (!result.TryGetValue(body, out var group)) result.Add(body, group = []);
            group.Add(rva);
        }
        return result;
    }

    private int FindLeafBodyLength(uint rva)
    {
        if (!Map(rva, true, out int offset, out int available)) return 0;
        var reader = new ByteArrayCodeReader(image, offset, Math.Min(available, 128));
        var decoder = Decoder.Create(64, reader);
        decoder.IP = rva;
        while (reader.CanReadByte)
        {
            decoder.Decode(out var instruction);
            if (instruction.IsInvalid || instruction.FlowControl is FlowControl.ConditionalBranch or FlowControl.IndirectBranch) return 0;
            if (instruction.FlowControl is FlowControl.Return or FlowControl.UnconditionalBranch) return reader.Position;
        }
        return 0;
    }

    private BodyFingerprint? Fingerprint(uint rva, int length)
    {
        if (length is <= 0 or > 0x10000 || !Map(rva, true, out int offset, out int available) || available < length) return null;
        var reader = new ByteArrayCodeReader(image, offset, length);
        var decoder = Decoder.Create(64, reader);
        decoder.IP = rva;
        ulong hash = 14695981039346656037;
        while (reader.CanReadByte)
        {
            int position = reader.Position;
            decoder.Decode(out var instruction);
            if (instruction.IsInvalid) return null;
            ConstantOffsets operands = decoder.GetConstantOffsets(in instruction);
            var reference = ReadSymbolReference(in instruction, operands);
            bool masked = reference is { } edge && (edge.Kind == "Data" || edge.Target < rva || edge.Target - rva >= length);
            int volatileSize = instruction.IsIPRelativeMemoryOperand ? operands.DisplacementSize : operands.ImmediateSize;
            for (int i = 0; i < instruction.Length; i++)
            {
                byte value = masked && i >= reference!.Value.Offset && i < reference.Value.Offset + volatileSize
                    ? (byte)0 : image[offset + position + i];
                hash = unchecked((hash ^ value) * 1099511628211);
            }
        }
        return new(length, hash);
    }

    private IEnumerable<(uint Site, SymbolReference Reference)> ReadBodyReferences(uint rva, int length)
    {
        if (!Map(rva, true, out int offset, out int available) || available < length) yield break;
        var reader = new ByteArrayCodeReader(image, offset, length);
        var decoder = Decoder.Create(64, reader);
        decoder.IP = rva;
        while (reader.CanReadByte)
        {
            decoder.Decode(out var instruction);
            if (instruction.IsInvalid) yield break;
            if (ReadSymbolReference(in instruction, decoder.GetConstantOffsets(in instruction)) is { } edge)
                yield return ((uint)instruction.IP, edge);
        }
    }

    private static SymbolReference? ReadSymbolReference(in Instruction instruction, ConstantOffsets offsets)
    {
        if (instruction.IsIPRelativeMemoryOperand && instruction.IPRelativeMemoryAddress <= uint.MaxValue && offsets.DisplacementSize == 4)
            return new((uint)instruction.IPRelativeMemoryAddress, offsets.DisplacementOffset, (byte)instruction.Length, "Data");
        if (NearTarget(instruction) is uint target && offsets.ImmediateSize is 1 or 2 or 4)
            return new(target, offsets.ImmediateOffset, (byte)instruction.Length,
                instruction.FlowControl == FlowControl.Call ? "Call" : "Branch");
        return null;
    }
}
