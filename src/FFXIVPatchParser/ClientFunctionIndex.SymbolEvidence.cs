using System.Buffers.Binary;
using Iced.Intel;

namespace FFXIVPatchParser;

public sealed partial class ClientFunctionIndex
{
    private ClientSymbolCatalog CreateSymbolCatalog(string sourceBuild, string sourceCommit, string sourceHash,
        ClientTransferredSymbol[] symbols, CancellationToken token, ClientTransferredSymbol[]? repairedSupplemental = null)
    {
        var functions = DirectoryFunctions.Where(entry => entry.NameSource != null).ToDictionary(entry => entry.Rva);
        var supplemental = (repairedSupplemental ?? []).Concat(Functions.Select(entry =>
            new ClientTransferredSymbol(entry.Name, "Function", entry.Rva, entry.Rva, entry.Evidence, [])
                { Origin = "项目人工核对" })).Concat(Signatures.Where(signature => signature.TargetRva.HasValue).Select(signature =>
            new ClientTransferredSymbol(signature.Name, SignatureSymbolKind(signature), signature.TargetRva!.Value, signature.TargetRva,
                signature.Evidence, []) { Origin = "FFCS 签名" }))
            .GroupBy(symbol => (Name: NormalizeSymbolName(symbol.Name), symbol.Origin))
            .Select(group => group.LastOrDefault(symbol => symbol.TargetRva.HasValue) ?? group.First()).ToArray();
        var knownSymbols = symbols.Concat(supplemental).ToArray();
        var targets = functions.Keys.ToHashSet();
        foreach (var item in knownSymbols)
        {
            if (item.TargetRva is not uint rva) continue;
            targets.Add(rva);
            if (item.Kind == "Function" && !functions.ContainsKey(rva))
            {
                uint end = FindUnwind(rva) is { } range && range.Start == rva ? PrimaryRangeEnd(range) : rva + (uint)FindLeafBodyLength(rva);
                functions.Add(rva, new(rva, end, item.Name));
            }
        }
        var references = ReadSymbolCrossReferences(targets, functions.Values, token);
        uint[] knownTables = knownSymbols.Where(symbol => symbol.Kind == "VirtualTable").Select(symbol => symbol.TargetRva)
            .OfType<uint>().Distinct().Order().ToArray();
        var tableSizes = knownTables.Select((rva, index) => (rva, limit: index + 1 < knownTables.Length
            ? (int)Math.Min(128u, (knownTables[index + 1] - rva) / 8) : 128)).ToDictionary(entry => entry.rva, entry => entry.limit);
        var entries = new List<ClientSymbolLocation>(targets.Count);
        foreach (uint rva in targets.Order())
        {
            token.ThrowIfCancellationRequested();
            var uses = references.GetValueOrDefault(rva)?.OrderBy(site => site.SiteRva).ToArray() ?? [];
            int size = functions.TryGetValue(rva, out var function) ? checked((int)(function.EndRva - rva)) : 0;
            var patterns = new List<ClientSymbolPattern>();
            if (size > 0 && MakeSymbolPattern(rva, Math.Min(size, 36), null) is { } entryPattern) patterns.Add(entryPattern);
            foreach (var site in uses.Where(site => site.Kind != "Pointer").DistinctBy(site => site.FunctionRva).Take(4))
                if (MakeSymbolPattern(site.SiteRva, 32, rva) is { } referencePattern && !patterns.Contains(referencePattern))
                    patterns.Add(referencePattern);
            entries.Add(new(rva, size, patterns.ToArray(), uses)
            {
                FunctionFingerprint = Fingerprint(rva, size)?.Hash,
                VirtualSlots = tableSizes.TryGetValue(rva, out int limit) ? ReadVirtualTableSlots(rva, limit)
                    .Where(slot => targets.Contains(slot.FunctionRva)).ToArray() : null
            });
        }

        // 记录能用本构建原始字节反查回同一符号的签名，类似的短函数保留引用证据。
        var validated = MatchSymbolPatterns(entries.SelectMany(location => location.Patterns), token);
        var verified = entries.Select(location => location with
        {
            Patterns = location.Patterns.Where(pattern => validated.GetValueOrDefault(pattern) is [var hit] && hit == location.Rva).ToArray()
        }).ToArray();
        return new(Build, Sha256, sourceBuild, sourceCommit, sourceHash, symbols, verified)
        {
            SupplementalSymbols = supplemental,
            TimeDateStamp = TimeDateStamp
        };
    }

    private string SignatureSymbolKind(ClientSignatureResult signature) => signature.Kind switch
    {
        "Function" or "VirtualTable" => signature.Kind,
        _ when signature.Name.EndsWith(".Instance", StringComparison.Ordinal) || signature.IsPointer => "Instance",
        _ => IsWritableSymbol(signature.TargetRva!.Value) ? "Global" : "Constant"
    };

    private Dictionary<uint, List<ClientSymbolCrossReference>> ReadSymbolCrossReferences(HashSet<uint> targets,
        IEnumerable<ClientFunctionDirectoryEntry> additional, CancellationToken token)
    {
        var result = new Dictionary<uint, List<ClientSymbolCrossReference>>();
        var functions = DirectoryFunctions.Concat(additional).OrderBy(entry => entry.Rva).DistinctBy(entry => entry.Rva).ToArray();
        int current = -1;
        var listing = BuildImageListing(token);
        foreach (var (_, rva, _, code) in listing.EnumerateInstructions(0, false, token))
        {
            uint? target = code.IsIPRelativeMemoryOperand && code.IPRelativeMemoryAddress <= uint.MaxValue
                ? (uint)code.IPRelativeMemoryAddress : NearTarget(code);
            if (target is not uint address || !targets.Contains(address)) continue;
            while (current + 1 < functions.Length && functions[current + 1].Rva <= rva) current++;
            uint owner = current >= 0 && rva < functions[current].EndRva ? functions[current].Rva : 0;
            Add(address, new(rva, owner, code.IsIPRelativeMemoryOperand ? "Data" :
                code.FlowControl == FlowControl.Call ? "Call" : "Branch"));
        }
        foreach (uint site in ReadCodeRelocations(baseRelocationTable, executableOnly: false))
        {
            token.ThrowIfCancellationRequested();
            if (!Map(site, false, out int offset, out int available) || available < 8) continue;
            ulong va = BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(offset));
            if (va >= ImageBase && va - ImageBase <= uint.MaxValue && targets.Contains((uint)(va - ImageBase)))
                Add((uint)(va - ImageBase), new(site, 0, "Pointer"));
        }
        return result;

        void Add(uint target, ClientSymbolCrossReference reference)
        {
            if (!result.TryGetValue(target, out var list)) result.Add(target, list = []);
            list.Add(reference);
        }
    }

    private ClientSymbolPattern? MakeSymbolPattern(uint start, int length, uint? referenceTarget)
    {
        if (length < 6 || !Map(start, true, out int offset, out int available)) return null;
        length = Math.Min(length, available);
        var reader = new ByteArrayCodeReader(image, offset, length);
        var decoder = Decoder.Create(64, reader);
        decoder.IP = start;
        int? relativeOffset = null;
        int relativeNext = 0, end = 0;
        Span<bool> wildcards = stackalloc bool[length];
        wildcards.Clear();
        while (reader.CanReadByte)
        {
            int position = reader.Position;
            decoder.Decode(out var instruction);
            if (instruction.IsInvalid) break;
            ConstantOffsets fields = decoder.GetConstantOffsets(in instruction);
            if (ReadSymbolReference(in instruction, fields) is { } edge)
            {
                int size = instruction.IsIPRelativeMemoryOperand ? fields.DisplacementSize : fields.ImmediateSize;
                if (position == 0 && edge.Target == referenceTarget && size == 4)
                {
                    relativeOffset = edge.Offset;
                    relativeNext = edge.Next;
                }
                if (edge.Kind == "Data" || edge.Target < start || edge.Target - start >= length)
                    wildcards.Slice(position + edge.Offset, size).Fill(true);
            }
            end = reader.Position;
            if (instruction.FlowControl is FlowControl.Return or FlowControl.UnconditionalBranch or FlowControl.IndirectBranch) break;
        }
        if (referenceTarget.HasValue && relativeOffset == null) return null;
        var words = new string[end];
        int fixedBytes = 0;
        for (int i = 0; i < end; i++)
        {
            words[i] = wildcards[i] ? "??" : image[offset + i].ToString("X2");
            if (!wildcards[i]) fixedBytes++;
        }
        return fixedBytes >= 8 ? new(string.Join(' ', words), relativeOffset, relativeNext) : null;
    }

    private Dictionary<ClientSymbolPattern, uint[]> MatchSymbolPatterns(IEnumerable<ClientSymbolPattern> patterns, CancellationToken token)
    {
        var descriptors = patterns.Distinct().ToArray();
        var signatures = descriptors.Select(pattern => pattern.Pattern).Distinct(StringComparer.Ordinal).ToArray();
        var compiled = signatures.Select(CompilePattern).ToArray();
        List<uint>[] hits = signatures.Select(_ => new List<uint>()).ToArray();
        foreach (var section in sections.Where(section => section.Name == ".text"))
        {
            uint start = (uint)section.VirtualAddress;
            if (Map(start, true, out int offset, out int length))
                MatchSection(image.AsSpan(offset, length), start, compiled, hits, token);
        }
        var lookup = signatures.Select((pattern, i) => (pattern, i)).ToDictionary(entry => entry.pattern, entry => hits[entry.i]);
        var result = new Dictionary<ClientSymbolPattern, uint[]>();
        foreach (var descriptor in descriptors)
        {
            token.ThrowIfCancellationRequested();
            result.Add(descriptor, lookup[descriptor.Pattern].Select(site => ResolveSymbolPattern(descriptor, site))
                .OfType<uint>().Distinct().Take(33).ToArray());
        }
        return result;
    }

    private uint? ResolveSymbolPattern(ClientSymbolPattern pattern, uint site)
    {
        if (pattern.RelativeOffset is not int relative) return site;
        if (!Map(site + (uint)relative, true, out int offset, out int available) || available < 4) return null;
        long target = (long)site + pattern.NextOffset + BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset));
        return target is >= 0 and <= uint.MaxValue ? (uint)target : null;
    }

    public ClientSymbolCatalog RepairSymbols(ClientSymbolCatalog previous, CancellationToken token = default)
    {
        if (Sha256.Equals(previous.Sha256, StringComparison.OrdinalIgnoreCase)) return previous;
        var oldSymbols = previous.Symbols.Concat(previous.SupplementalSymbols).Where(symbol => symbol.TargetRva.HasValue)
            .ToLookup(symbol => symbol.TargetRva!.Value);
        var kinds = oldSymbols
            .ToDictionary(group => group.Key, group => group.Select(symbol => symbol.Kind).Distinct().ToArray());
        var named = ReadIndependentSymbolNames();
        var anchors = new Dictionary<uint, SymbolMatch>();
        var candidates = new Dictionary<uint, uint[]>();
        var signatures = MatchSymbolPatterns(previous.Locations.SelectMany(location => location.Patterns), token);
        var fingerprints = previous.Locations.Where(location => location.FunctionFingerprint.HasValue)
            .Select(location => new BodyFingerprint(location.FunctionLength, location.FunctionFingerprint!.Value)).ToHashSet();
        var byFingerprint = FindFunctionFingerprints(fingerprints, token);
        var sourceBodies = previous.Locations.Where(location => location.FunctionFingerprint.HasValue)
            .ToLookup(location => new BodyFingerprint(location.FunctionLength, location.FunctionFingerprint!.Value), location => location.Rva);
        foreach (var location in previous.Locations)
        {
            token.ThrowIfCancellationRequested();
            uint rva = location.Rva;
            var hits = location.Patterns.Select(pattern => signatures[pattern].Where(target => Fits(location, target)).ToArray())
                .Where(list => list.Length > 0).ToArray();
            candidates[rva] = hits.SelectMany(list => list).Distinct().Order().Take(32).ToArray();
            var independent = oldSymbols[rva].SelectMany(symbol => named.GetValueOrDefault(NormalizeSymbolName(symbol.Name)) ?? [])
                .Where(target => Fits(location, target)).Distinct().ToArray();
            if (independent is [var existing])
            {
                anchors[rva] = new(existing, "新构建独立匹配的 FFCS 签名或人工核对入口");
                continue;
            }
            var unique = hits.Where(list => list.Length == 1).Select(list => list[0]).Distinct().ToArray();
            if (unique.Length == 1 && hits.All(list => list.Contains(unique[0])))
                anchors[rva] = new(unique[0], "已保存的签名在新构建唯一定位");
            else if (unique.Length == 0 && location.FunctionFingerprint is ulong hash &&
                byFingerprint.GetValueOrDefault(new(location.FunctionLength, hash)) is [uint entry])
                anchors[rva] = new(entry, "唯一完整函数指纹");
        }

        var bodyChecks = new Dictionary<uint, bool>();
        var metadata = previous.Locations.ToDictionary(location => location.Rva);
        int before;
        do
        {
            before = anchors.Count;
            var sorted = anchors.OrderBy(item => item.Key).ToArray();
            int after = 0;
            foreach (var location in previous.Locations)
            {
                token.ThrowIfCancellationRequested();
                uint old = location.Rva;
                while (after < sorted.Length && sorted[after].Key <= old) after++;
                if (anchors.ContainsKey(old)) continue;
                uint? neighbor = null;
                if (after > 0 && after < sorted.Length)
                {
                    var left = sorted[after - 1];
                    var right = sorted[after];
                    if (location.FunctionFingerprint is ulong bodyHash && right.Key - left.Key <= 0x40000 &&
                        left.Value.Rva < right.Value.Rva && right.Value.Rva - left.Value.Rva <= 0x40000 &&
                        SymbolSection(left.Value.Rva) == SymbolSection(right.Value.Rva))
                    {
                        var body = new BodyFingerprint(location.FunctionLength, bodyHash);
                        if (byFingerprint.TryGetValue(body, out var matches) &&
                            sourceBodies[body].Count(rva => left.Key < rva && rva < right.Key) == 1 &&
                            matches.Where(rva => left.Value.Rva < rva && rva < right.Value.Rva).Take(2).ToArray() is [var match] &&
                            Fits(location, match) && (candidates[old].Length == 0 || candidates[old].Contains(match)))
                        {
                            anchors[old] = new(match, "相邻锚点之间仅有一个同长度、同归一化指纹的函数");
                            continue;
                        }
                    }
                    if (right.Key - left.Key <= 0x40000 && (long)left.Value.Rva - left.Key == (long)right.Value.Rva - right.Key)
                    {
                        uint target = left.Value.Rva + (old - left.Key);
                        if (Fits(location, target) && SymbolSection(target) == SymbolSection(left.Value.Rva) &&
                            SymbolSection(target) == SymbolSection(right.Value.Rva))
                        {
                            neighbor = target;
                            if (location.FunctionFingerprint is ulong expected && Fingerprint(target, location.FunctionLength)?.Hash == expected)
                            {
                                anchors[old] = new(target, "新构建相邻锚点的顺序和偏移一致，函数指纹相同");
                                continue;
                            }
                        }
                    }
                }
                var tableCandidates = Array.Empty<uint>();
                if (location.VirtualSlots is { Length: > 0 } slots)
                {
                    var known = slots.Where(slot => anchors.ContainsKey(slot.FunctionRva))
                        .Select(slot => (slot.Index, anchors[slot.FunctionRva].Rva)).ToArray();
                    if (known.Length > 0)
                    {
                        tableCandidates = FindVirtualTables(known, token);
                        if (tableCandidates is [var table] &&
                            (known.Select(slot => slot.Rva).Distinct().Take(2).Count() == 2 || neighbor == table))
                        {
                            anchors[old] = new(table, "新构建中已重定位的虚表槽顺序一致");
                            continue;
                        }
                    }
                }
                var verified = new Dictionary<uint, HashSet<uint>>();
                foreach (var reference in location.References)
                {
                    uint owner = reference.FunctionRva;
                    if (owner == 0 || reference.Kind == "Pointer" || !anchors.TryGetValue(owner, out var mapped) ||
                        metadata.GetValueOrDefault(owner) is not { FunctionFingerprint: { } hash } caller) continue;
                    if (!bodyChecks.TryGetValue(owner, out bool identical))
                        bodyChecks[owner] = identical = Fingerprint(mapped.Rva, caller.FunctionLength)?.Hash == hash;
                    if (!identical || !Map(mapped.Rva + reference.SiteRva - owner, true, out int offset, out int available)) continue;
                    var reader = new ByteArrayCodeReader(image, offset, Math.Min(available, 15));
                    var decoder = Decoder.Create(64, reader);
                    decoder.IP = mapped.Rva + reference.SiteRva - owner;
                    decoder.Decode(out var instruction);
                    if (ReadSymbolReference(in instruction, decoder.GetConstantOffsets(in instruction)) is not { } edge ||
                        edge.Kind != reference.Kind || !Fits(location, edge.Target)) continue;
                    if (!verified.TryGetValue(edge.Target, out var callers)) verified.Add(edge.Target, callers = []);
                    callers.Add(owner);
                }
                if (verified.Count == 1)
                {
                    var (target, callers) = verified.First();
                    if (callers.Count >= 2 || neighbor == target || location.FunctionFingerprint is ulong hash &&
                        Fingerprint(target, location.FunctionLength)?.Hash == hash)
                        anchors[old] = new(target, $"{callers.Count} 个已重定位调用方的交叉引用");
                }
                candidates[old] = candidates[old].Concat(verified.Keys).Concat(tableCandidates)
                    .Concat(neighbor is uint address ? [address] : Array.Empty<uint>()).Distinct().Order().Take(32).ToArray();
            }
        } while (anchors.Count > before);

        var collided = anchors.GroupBy(pair => pair.Value.Rva).Where(group => group.Count() > 1)
            .SelectMany(group => group.Select(pair => pair.Key)).ToHashSet();
        return CreateSymbolCatalog(previous.SourceBuild, previous.SourceCommit, previous.SourceSha256,
            previous.Symbols.Select(Repair).ToArray(), token, previous.SupplementalSymbols.Select(Repair).ToArray());

        ClientTransferredSymbol Repair(ClientTransferredSymbol symbol)
        {
            if (symbol.TargetRva is not uint old) return symbol with { Candidates = [] };
            if (collided.Contains(old))
                return symbol with { TargetRva = null, Evidence = "新构建中多个原地址指向同一候选，需复核", Candidates = [anchors[old].Rva] };
            return anchors.TryGetValue(old, out var located) && IsSymbolTarget(located.Rva, symbol.Kind)
                ? symbol with { TargetRva = located.Rva, Evidence = located.Evidence, Candidates = [located.Rva] } :
                symbol with { TargetRva = null, Evidence = "新构建中的候选尚需复核", Candidates = candidates.GetValueOrDefault(old) ?? [] };
        }

        bool Fits(ClientSymbolLocation location, uint target) => kinds.TryGetValue(location.Rva, out var expected)
            ? expected.Any(kind => IsSymbolTarget(target, kind)) : location.FunctionLength > 0 ? IsSymbolTarget(target, "Function") : IsSymbolTarget(target, "Global");
    }
}
