using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace FFXIVPatchParser;

public sealed record ClientFunctionNote(uint Rva, string Text)
{
    public IReadOnlyList<uint> GameIdRvas { get; init; } = [];
    public string Comment { get; init; } = "";
}
public sealed record ClientFunctionParameterDoc(string Name, string Description);
public sealed record ClientFunctionDocumentation(string Summary, IReadOnlyList<ClientFunctionParameterDoc> Parameters, string Returns);
public readonly record struct ClientFunctionDirectoryEntry(uint Rva, uint EndRva, string Name)
{
    public string? NameSource { get; init; }
}
public sealed record ClientFunctionAnnotation(uint Rva, string Kind, uint Id, string Evidence = "")
{
    public int? OperandIndex { get; init; }
}
public sealed record ClientFunctionEntry(string Name, string Title, string Category, uint Rva, uint EndRva,
    long FileOffset, string Evidence, IReadOnlyList<ClientFunctionNote> Pseudocode,
    IReadOnlyList<ClientFunctionAnnotation> Annotations)
{
    public IReadOnlyList<uint> VerifiedCallerRvas { get; init; } = [];
    public string EntrySignature { get; init; } = "";
    public IReadOnlyList<uint> RecoveredBranchRvas { get; init; } = [];
    public IReadOnlyDictionary<string, string> CppLocalNames { get; init; } = new Dictionary<string, string>();
    public ClientFunctionDocumentation? FunctionDocumentation { get; init; }
    // 非零 RVA 指向相应语句的代表指令。仅用于结构排版的行使用 0。
    public IReadOnlyList<ClientFunctionNote> CppPseudocode { get; init; } = [];
}
public sealed record ClientFunctionInstruction(uint Rva, long FileOffset, string Bytes, string Text,
    string Flow, uint? TargetRva, uint? FallThroughRva)
{
    public Iced.Intel.Instruction Encoding { get; init; }
    public string Mnemonic => Encoding.Mnemonic.ToString();
    internal Iced.Intel.ConstantOffsets ConstantOffsets { get; init; }
    internal bool HasLocalBranchTarget { get; init; }

    public bool TryGetImmediateAtByte(int byteOffset, out uint value)
    {
        value = 0;
        var offsets = ConstantOffsets;
        bool second = byteOffset >= offsets.ImmediateOffset2 && byteOffset < offsets.ImmediateOffset2 + offsets.ImmediateSize2;
        if (!second && (byteOffset < offsets.ImmediateOffset || byteOffset >= offsets.ImmediateOffset + offsets.ImmediateSize))
            return false;
        for (int operand = 0; operand < Encoding.OpCount; operand++)
        {
            var kind = Encoding.GetOpKind(operand);
            if (kind < Iced.Intel.OpKind.Immediate8 || kind > Iced.Intel.OpKind.Immediate32to64 ||
                (kind == Iced.Intel.OpKind.Immediate8_2nd) != second) continue;
            ulong immediate = Encoding.GetImmediate(operand);
            if (immediate > uint.MaxValue) return false;
            value = (uint)immediate;
            return true;
        }
        return false;
    }
}
public sealed record ClientFunctionCaller(uint Rva, uint FunctionRva, string FunctionName);
public sealed record ClientFunctionAnalysis(ClientFunctionEntry Entry, IReadOnlyList<ClientFunctionInstruction> Instructions,
    IReadOnlyList<ClientFunctionCaller> Callers, IReadOnlyList<ClientFunctionNote> ControlFlow);

public sealed partial class LocalGameSource
{
    public ClientFunctionIndex ReadClientFunctionIndex(CancellationToken token = default) =>
        ClientFunctionIndex.Open(FindGameExecutable() ?? throw new FileNotFoundException("已连接的游戏目录中没有 ffxiv_dx11.exe。"),
            token, connectedBuild: GameVersion, game: this);
}

public sealed partial class ClientFunctionIndex
{
    private readonly byte[] image;
    private readonly string executablePath;
    private readonly SectionHeader[] sections;
    private readonly DirectoryEntry baseRelocationTable;
    private readonly record struct CodeRange(uint Start, uint End, uint? ChainedParent = null);
    private readonly CodeRange[] unwind;
    private readonly CodeRange[] catalogLeafRanges = [];
    private readonly Dictionary<uint, uint> unwindRoots = [];
    private readonly Dictionary<uint, CodeRange[]> unwindGroups = [];
    private readonly SortedSet<uint> verifiedCallSites = [];
    private sealed record Catalog(string Build, string Sha256, ClientFunctionEntry[] Functions)
    {
        public CodeRange[] LeafRanges { get; init; } = [];
        public SignatureCorrection[] SignatureCorrections { get; init; } = [];
        public GameIdParameter[] GameIdParameters { get; init; } = [];
        public uint? ClassJobFieldRva { get; init; }
    }

    public string Build { get; }
    public string Sha256 { get; }
    public ulong ImageBase { get; }
    public uint TimeDateStamp { get; }
    public bool CatalogMatched { get; }
    public IReadOnlyList<ClientFunctionEntry> Functions { get; }
    public IReadOnlyList<ClientFunctionDirectoryEntry> DirectoryFunctions { get; private set; }
    public int UnwindRangeCount => unwind.Length;

    public static ClientFunctionIndex Open(string executablePath, CancellationToken token = default, bool loadSymbolCatalog = true,
        string? connectedBuild = null, LocalGameSource? game = null, bool compareToBaseline = false)
    {
        token.ThrowIfCancellationRequested();
        using var file = File.OpenRead(executablePath);
        if (file.Length > 512L * 1024 * 1024) throw new InvalidDataException("客户端 EXE 超过 512 MiB 的读取上限。");
        using var pe = new PEReader(file, PEStreamOptions.LeaveOpen);
        var headers = pe.PEHeaders;
        if (headers.CoffHeader.Machine != Machine.Amd64 || headers.PEHeader?.Magic != PEMagic.PE32Plus)
            throw new InvalidDataException("函数研究支持 x64 PE32+ 客户端。");
        file.Position = 0;
        var bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        token.ThrowIfCancellationRequested();
        var index = new ClientFunctionIndex(bytes, headers, Path.GetFullPath(executablePath), loadSymbolCatalog, connectedBuild,
            compareToBaseline, token);
        if (game != null && index.MatchesGameSource(game)) index.BindExcelGetters(game, token);
        return index;
    }

    private ClientFunctionIndex(byte[] bytes, PEHeaders headers, string executablePath, bool loadSymbolCatalog, string? connectedBuild,
        bool compareToBaseline, CancellationToken token)
    {
        this.executablePath = executablePath;
        image = bytes;
        sections = headers.SectionHeaders.ToArray();
        var header = headers.PEHeader!;
        ImageBase = header.ImageBase;
        LoadImports(header.ImportTableDirectory, delayed: false);
        LoadImports(header.DelayImportTableDirectory, delayed: true);
        baseRelocationTable = header.BaseRelocationTableDirectory;
        relocatedPointers = ReadCodeRelocations(baseRelocationTable);
        TimeDateStamp = unchecked((uint)headers.CoffHeader.TimeDateStamp);
        Sha256 = Convert.ToHexString(SHA256.HashData(image));
        unwind = ReadUnwindRanges(header.ExceptionTableDirectory, token);
        IndexChains(token);
        Build = Sha256 == "15A24E8E26491B0CD0CB210897B8CC3540B786CF9D982E4102F6681FEFDB3FB4"
            ? "2026.11.25.0000.0000" : "未收录构建";
        Functions = [];
        SignatureCorrection[] corrections = [];
        var asm = typeof(ClientFunctionIndex).Assembly;
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith("FFXIVPatchParser.Definitions.ClientFunctions.", StringComparison.Ordinal)))
        {
            using var stream = asm.GetManifestResourceStream(name)!;
            var catalog = JsonSerializer.Deserialize<Catalog>(stream, options) ?? throw new InvalidDataException("函数目录为空。");
            if (!string.Equals(catalog.Sha256, Sha256, StringComparison.OrdinalIgnoreCase)) continue;
            CatalogMatched = true;
            Build = catalog.Build;
            catalogLeafRanges = catalog.LeafRanges.OrderBy(range => range.Start).ToArray();
            foreach (var range in catalogLeafRanges)
                if (!TryGetBytes(range.Start, range.End, out _))
                    throw new InvalidDataException($"函数目录中的叶函数 0x{range.Start:X} 超出了可执行节。");
            Functions = catalog.Functions.Select(entry =>
            {
                if (!TryGetBytes(entry.Rva, entry.EndRva, out var offset))
                    throw new InvalidDataException($"函数目录中的 {entry.Name} 超出了可执行节。");
                return entry with { FileOffset = offset };
            }).OrderBy(f => f.Rva).ToArray();
            foreach (var function in Functions)
                foreach (var site in function.VerifiedCallerRvas)
                    VerifyCallSite(site, function);
            corrections = catalog.SignatureCorrections;
            gameIdParameters = catalog.GameIdParameters.ToDictionary(parameter => parameter.Rva);
            classJobFieldRva = catalog.ClassJobFieldRva;
            break;
        }
        Signatures = ScanSignatures(corrections, token);
        IndexSignatureNames(token);
        IndexGameIdParameters();
        var symbolCatalog = loadSymbolCatalog ? ReadExactSymbolCatalog() : null;
        if (Build == "未收录构建")
        {
            if (!string.IsNullOrEmpty(connectedBuild)) Build = connectedBuild;
            else if (symbolCatalog?.Sha256.Equals(Sha256, StringComparison.OrdinalIgnoreCase) == true)
                Build = symbolCatalog.Build;
        }
        ApplySymbolCatalog(symbolCatalog, token);
        DirectoryFunctions = BuildDirectory();
        if (loadSymbolCatalog && RepairInstalledSymbolCatalog(connectedBuild, compareToBaseline, token)) DirectoryFunctions = BuildDirectory();
    }

    private ClientFunctionDirectoryEntry[] BuildDirectory()
    {
        var entries = new Dictionary<uint, ClientFunctionDirectoryEntry>(unwind.Length);
        foreach (var range in unwind)
        {
            if (unwindRoots.ContainsKey(range.Start)) continue;
            entries.TryAdd(range.Start, new(range.Start, PrimaryRangeEnd(range), $"sub_{range.Start:X}"));
        }
        foreach (var range in catalogLeafRanges)
            entries.TryAdd(range.Start, new(range.Start, range.End, $"sub_{range.Start:X}"));
        foreach (var getter in excelGetters.Values)
        {
            if (!Map(getter.Rva, true, out _, out int available)) continue;
            uint end = entries.TryGetValue(getter.Rva, out var old) ? old.EndRva : ManualRangeEnd(getter.Rva, available);
            entries[getter.Rva] = new(getter.Rva, end, excelGetterNames[getter.Rva]) { NameSource = "EXD 表号" };
        }
        foreach (var (rva, entry) in signatureFunctions)
            entries[rva] = new(entry.Rva, entry.EndRva, entry.Name)
            {
                NameSource = transferredFunctionSources.TryGetValue(rva, out string? origin)
                    ? origin : "FFCS 签名"
            };
        foreach (var entry in Functions)
            entries[entry.Rva] = new(entry.Rva, entry.EndRva, entry.Name)
            {
                NameSource = (entries.GetValueOrDefault(entry.Rva).NameSource is { Length: > 0 } source
                    ? $"{source} · 人工复核" : "项目人工核对")
            };
        return entries.Values.OrderBy(entry => entry.Rva).ToArray();
    }

    private void IndexChains(CancellationToken token)
    {
        var groups = new Dictionary<uint, List<CodeRange>>();
        foreach (var range in unwind)
        {
            if (range.ChainedParent == null) continue;
            token.ThrowIfCancellationRequested();
            var root = range;
            // MSVC 的附属区间可以链到另一个附属区间。遇到损坏或循环的记录保留独立入口。
            var visited = new HashSet<uint> { root.Start };
            while (root.ChainedParent is { } parent && FindUnwind(parent) is { } next &&
                next.Start == parent && visited.Add(parent))
                root = next;
            if (root.ChainedParent != null || root.Start == range.Start) continue;
            unwindRoots[range.Start] = root.Start;
            if (!groups.TryGetValue(root.Start, out var group)) groups[root.Start] = group = [root];
            group.Add(range);
        }
        foreach (var (root, group) in groups)
        {
            var merged = new List<CodeRange>();
            foreach (var range in group.OrderBy(range => range.Start))
            {
                if (merged.Count != 0 && merged[^1].End == range.Start &&
                    TryGetBytes(merged[^1].Start, range.End, out _))
                    merged[^1] = new(merged[^1].Start, range.End);
                else
                    merged.Add(range);
            }
            unwindGroups.Add(root, merged.ToArray());
        }
    }

    private uint PrimaryRangeEnd(CodeRange range) => unwindGroups.TryGetValue(range.Start, out var ranges)
        ? ranges.First(part => part.Start <= range.Start && range.Start < part.End).End : range.End;

    private CodeRange[] FunctionRanges(ClientFunctionEntry entry) =>
        unwindGroups.TryGetValue(entry.Rva, out var ranges) &&
        (entry.Category == ".pdata" || ranges.Any(range => range.Start <= entry.Rva && entry.Rva < range.End && range.End == entry.EndRva))
            ? ranges : [new(entry.Rva, entry.EndRva)];

    private CodeRange[] ReadUnwindRanges(DirectoryEntry directory, CancellationToken token)
    {
        if (directory.Size == 0) return [];
        var rva = unchecked((uint)directory.RelativeVirtualAddress);
        if (directory.Size < 0 || directory.Size % 12 != 0 || !Map(rva, false, out var offset, out var available) || directory.Size > available)
            throw new InvalidDataException("PE 异常目录超出节范围或含有不完整的 x64 展开记录。");
        var ranges = new List<CodeRange>();
        for (int i = 0; i < directory.Size; i += 12)
        {
            if ((i & 0xFFF) == 0) token.ThrowIfCancellationRequested();
            var record = image.AsSpan(offset + i, 12);
            var start = BinaryPrimitives.ReadUInt32LittleEndian(record);
            var end = BinaryPrimitives.ReadUInt32LittleEndian(record[4..]);
            if (TryGetBytes(start, end, out _))
                ranges.Add(new(start, end, ReadChainedParent(BinaryPrimitives.ReadUInt32LittleEndian(record[8..]))));
        }
        return ranges.OrderBy(r => r.Start).ToArray();
    }

    private uint? ReadChainedParent(uint unwindInfo)
    {
        if (!Map(unwindInfo, false, out int offset, out int available) || available < 4) return null;
        var versionAndFlags = image[offset];
        if ((versionAndFlags & 7) is not (1 or 2) || (versionAndFlags & (4 << 3)) == 0) return null;
        // UNW_FLAG_CHAININFO 的附加 RUNTIME_FUNCTION 位于按 4 字节对齐的 UNWIND_CODE 数组之后。
        int chainOffset = 4 + ((image[offset + 2] + 1) & ~1) * 2;
        return chainOffset + 12 <= available ? BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(offset + chainOffset)) : null;
    }

    private bool Map(uint rva, bool executable, out int offset, out int available)
    {
        foreach (var section in sections)
        {
            if (executable && !section.SectionCharacteristics.HasFlag(SectionCharacteristics.MemExecute)) continue;
            if (section.PointerToRawData < 0 || section.SizeOfRawData <= 0 || section.VirtualSize < 0) continue;
            long delta = (long)rva - unchecked((uint)section.VirtualAddress);
            int size = section.VirtualSize == 0 ? section.SizeOfRawData : Math.Min(section.SizeOfRawData, section.VirtualSize);
            long raw = section.PointerToRawData + delta;
            if (delta < 0 || delta >= size || raw >= image.Length) continue;
            offset = (int)raw;
            available = (int)Math.Min(size - delta, image.Length - raw);
            return true;
        }
        offset = available = 0;
        return false;
    }

    public bool TryMapRvaToFileOffset(uint rva, out long offset)
    {
        bool mapped = Map(rva, false, out var raw, out _);
        offset = raw;
        return mapped;
    }

    private bool TryGetBytes(uint start, uint end, out int offset) =>
        Map(start, true, out offset, out var available) && end > start && end - start <= available;

    private CodeRange? FindUnwind(uint rva) => FindCodeRange(unwind, rva);

    private static CodeRange? FindCodeRange(CodeRange[] ranges, uint rva)
    {
        int lo = 0, hi = ranges.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (ranges[mid].Start <= rva) lo = mid + 1;
            else hi = mid;
        }
        return lo > 0 && rva < ranges[lo - 1].End ? ranges[lo - 1] : null;
    }

    public ClientFunctionEntry? FindFunction(uint rva)
    {
        var known = Functions.FirstOrDefault(f => f.Rva <= rva && rva < f.EndRva);
        if (known != null) return known;
        if (signatureFunctions.TryGetValue(rva, out var named)) return named;
        if (FindUnwind(rva) is not { } range)
        {
            if (FindCodeRange(catalogLeafRanges, rva) is not { } leaf) return FindSignatureLeaf(rva);
            return signatureFunctions.TryGetValue(leaf.Start, out var symbol)
                ? symbol with { EndRva = leaf.End }
                : ManualEntry(leaf, "由客户端指令、对齐边界及可用交叉引用识别的叶函数。", "叶函数");
        }
        if (unwindRoots.TryGetValue(range.Start, out uint root)) range = FindUnwind(root)!.Value;
        return Functions.FirstOrDefault(f => f.Rva == range.Start) ?? signatureFunctions.GetValueOrDefault(range.Start) ??
            ManualEntry(new(range.Start, PrimaryRangeEnd(range)), "本地 PE 异常目录中的主展开区间与链式附属区间。", ".pdata");
    }

    private ClientFunctionEntry ManualEntry(CodeRange range, string evidence, string category = "手工地址")
    {
        TryMapRvaToFileOffset(range.Start, out long offset);
        string name = $"sub_{range.Start:X}";
        return new(name, name, category, range.Start, range.End, offset, evidence, [], []);
    }

    public ClientFunctionAnalysis AnalyzeManual(uint rva, CancellationToken token = default) =>
        AnalyzeAddress(rva, token, includeCallers: true);

    public ClientFunctionAnalysis DisassembleManual(uint rva, CancellationToken token = default) =>
        AnalyzeAddress(rva, token, includeCallers: false);

    private ClientFunctionAnalysis AnalyzeAddress(uint rva, CancellationToken token, bool includeCallers)
    {
        if (!Map(rva, true, out _, out var available)) throw new ArgumentOutOfRangeException(nameof(rva), "该 RVA 没有可执行节文件字节。");
        var entry = FindFunction(rva) ?? ManualEntry(new(rva, ManualRangeEnd(rva, available)), $"手工指定 RVA 0x{rva:X}。缺少展开记录，从指定地址沿可达指令解码，范围截止于下一个展开区间或可执行节边界，最多 2 MiB。");
        return AnalyzeRange(entry, token, callers: includeCallers ? null : []);
    }

    private uint ManualRangeEnd(uint rva, int available)
    {
        uint end = checked(rva + (uint)Math.Min(available, 2 * 1024 * 1024));
        int lo = 0, hi = unwind.Length;
        while (lo < hi)
        {
            int middle = lo + (hi - lo) / 2;
            if (unwind[middle].Start <= rva) lo = middle + 1;
            else hi = middle;
        }
        return lo < unwind.Length ? Math.Min(end, unwind[lo].Start) : end;
    }
}
