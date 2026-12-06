using System.Buffers.Binary;
using System.Numerics;
using System.Reflection.PortableExecutable;
using Rune = System.Text.Rune;
using Iced.Intel;

namespace FFXIVPatchParser;

public sealed record ClientImageRow(uint? Rva, long? FileOffset, int Length, string Section,
    string Bytes, string Text, ClientFunctionInstruction? Instruction, ClientImageField? Field = null,
    string? DefaultComment = null, bool IsAscii = false)
{
    public ClientFunctionDirectoryEntry? FunctionDeclaration { get; init; }
    public uint? SectionDeclaration { get; init; }
    public bool StartsRegion { get; init; }
    public uint? PointerTargetRva { get; init; }
    public string? PointerString { get; init; }
    public ClientInstructionToken? ImportInitialValue { get; init; }
    public ClientInstructionToken? DataSymbol { get; init; }
    public string? DataValue { get; init; }
    public bool IsStringLiteral { get; init; }
    public ClientImageVirtualSlot? VirtualSlot { get; init; }
    public ClientImageVirtualTable? VirtualTable { get; init; }
    public int JumpCount { get; init; }
    public int? ReferenceCount { get; init; }
    public ClientRichHeaderEntry? RichEntry { get; init; }
    public bool IsRichColumnHeader { get; init; }
    public ClientFunctionInstruction? DosInstruction { get; init; }
}

public sealed record ClientImageVirtualSlot(uint TableRva, int Index, string FallbackName)
{
    public string? DeclaredName { get; init; }
    public string? Prototype { get; init; }
}
public sealed record ClientImageVirtualTable(uint Rva, string Name, int SlotCount, bool IsComplete);

public sealed record ClientImageField(string Type, string Name, string Value);

public sealed partial class ClientFunctionIndex
{
    private readonly SemaphoreSlim listingGate = new(1, 1);
    private ImageListing? cachedListing;

    public string? FindGeneratedStringName(uint rva) => Volatile.Read(ref cachedListing)?.GeneratedStringName(rva);
    public string? FindStringLiteral(uint rva) => Volatile.Read(ref cachedListing)?.ReadIndexedString(rva);

    public ImageListing BuildImageListing(CancellationToken token = default)
    {
        listingGate.Wait(token);
        try
        {
            if (cachedListing is { } existing) return existing;
            var listing = new ImageListing(this, token);
            Volatile.Write(ref cachedListing, listing);
            return listing;
        }
        finally { listingGate.Release(); }
    }

    public sealed partial class ImageListing
    {
        private sealed record SpanIndex(string Name, uint? Rva, int? Offset, int Size, int FirstRow,
            int Rows, byte[]? Lengths = null, int[]? Checkpoints = null, int? MappedSize = null, bool IsRichColumnHeader = false, int[]? DataOffsets = null);
        private sealed record HeaderBlock(int Size, string Text, string? Note = null, bool Ascii = false,
            ClientRichHeaderEntry? RichEntry = null, ClientFunctionInstruction? DosInstruction = null, bool HasRichColumnHeader = false);
        private const int Stride = 64;
        private const byte LengthMask = 0x1F;
        private const byte PaddingFlag = 0x40;
        private const byte InstructionFlag = 0x80;
        private const byte PaddingByte = 0xFE;
        private const byte InstructionTail = 0xFF;
        private readonly ClientFunctionIndex owner;
        private readonly string imageCacheKey;
        private readonly List<SpanIndex> spans = [];
        private readonly Dictionary<int, (int Size, string Name, string? Note)> fields = [];
        private readonly Dictionary<string, string> fieldNotes;
        private readonly string? coffTimestamp;
        private readonly Dictionary<int, HeaderBlock> headerBlocks = [];
        private readonly HashSet<uint> pointerLocations;
        private readonly HashSet<uint> executableStarts = [];
        private readonly record struct HiddenRows(int First, int After, int HiddenBefore);
        private HiddenRows[] hiddenRows = [];
        private SpanIndex[] rvaSpans = [], fileSpans = [];
        // 声明只存展示行号和目录下标；连续解码时按顺序推进游标。
        private int[] declarationRows = [], declarationFunctions = [];
        private readonly List<(int Row, uint Rva, string Name, int EndRawRow)> sectionDeclarations = [];
        private int rawCount;
        public int Count => rawCount + declarationRows.Length - (hiddenRows.Length == 0 ? 0 : hiddenRows[^1].HiddenBefore + hiddenRows[^1].After - hiddenRows[^1].First);

        internal ImageListing(ClientFunctionIndex owner, CancellationToken token)
        {
            this.owner = owner;
            ulong layout = 14695981039346656037;
            foreach (var function in owner.DirectoryFunctions)
            {
                layout = unchecked((layout ^ function.Rva) * 1099511628211);
                layout = unchecked((layout ^ function.EndRva) * 1099511628211);
            }
            imageCacheKey = $"{owner.Sha256}-{typeof(ImageListing).Module.ModuleVersionId:N}-{layout:X16}";
            using var stream = new MemoryStream(owner.image, false);
            using var pe = new PEReader(stream);
            var h = pe.PEHeaders;
            var header = h.PEHeader!;
            pointerLocations = owner.ReadCodeRelocations(header.BaseRelocationTableDirectory, executableOnly: false);
            fieldNotes = LocalGameSource.ReadPortableExecutableResearch(pe, owner.Build, out coffTimestamp, compactAddresses: true).Rows
                .ToDictionary(row => row[0], row => row[2] == row[3] ? row[2] : $"{row[2]} · {row[3]}");
            AddHeaderFields(h);
            var headerSize = Math.Min(owner.image.Length, header.SizeOfHeaders);
            var starts = new byte[headerSize];
            foreach (var (offset, field) in fields)
                if (offset >= 0 && offset + field.Size <= starts.Length) starts[offset] = (byte)field.Size;
            int stubEnd = Math.Min(headerSize, h.CoffHeaderStartOffset - 4);
            if (stubEnd > 64)
                AddRichBlocks(AddDosStubBlocks(stubEnd), stubEnd);
            int tableEnd = h.PEHeaderStartOffset + h.CoffHeader.SizeOfOptionalHeader + h.SectionHeaders.Length * 40;
            var sections = owner.sections.OrderBy(s => unchecked((uint)s.VirtualAddress)).ToArray();
            int extraHeaderAlignment = 0;
            if (tableEnd >= 0 && tableEnd < headerSize && owner.image.AsSpan(tableEnd, headerSize - tableEnd).IndexOfAnyExcept((byte)0) < 0)
            {
                if (headerSize == header.SizeOfHeaders && sections.Length > 0 &&
                    sections[0].PointerToRawData == headerSize &&
                    sections[0].VirtualAddress > headerSize && sections[0].VirtualAddress <= header.SizeOfImage &&
                    header.SectionAlignment > 0 &&
                    sections[0].VirtualAddress - headerSize < header.SectionAlignment &&
                    sections[0].VirtualAddress % header.SectionAlignment == 0)
                    extraHeaderAlignment = sections[0].VirtualAddress - headerSize;
                int physicalPadding = headerSize - tableEnd;
                string note = extraHeaderAlignment == 0 ? "文件头按 FileAlignment 补零" :
                    $"文件头补零 {physicalPadding:N0} 字节，映像对齐 {extraHeaderAlignment:N0} 字节";
                headerBlocks[tableEnd] = new(physicalPadding, $"对齐间隔 · {physicalPadding + extraHeaderAlignment:N0} 字节", note);
            }
            int next = 0;
            foreach (var (offset, block) in headerBlocks.OrderBy(pair => pair.Key))
            {
                Add("HEADER", (uint)next, next, offset - next, starts[next..offset], false, token);
                int? mappedSize = offset == tableEnd && extraHeaderAlignment > 0 ? block.Size + extraHeaderAlignment : null;
                spans.Add(new("HEADER", (uint)offset, offset, block.Size, rawCount++, 1, MappedSize: mappedSize));
                if (block.HasRichColumnHeader)
                    spans.Add(new("HEADER", null, null, 0, rawCount++, 1, IsRichColumnHeader: true));
                next = offset + block.Size;
            }
            Add("HEADER", (uint)next, next, headerSize - next, starts[next..], false, token);
            long lastRva = headerSize + extraHeaderAlignment;
            foreach (var section in sections)
            {
                token.ThrowIfCancellationRequested();
                uint rva = unchecked((uint)section.VirtualAddress);
                int raw = section.PointerToRawData;
                int size = raw < 0 || raw >= owner.image.Length ? 0 :
                    Math.Clamp(section.SizeOfRawData, 0, owner.image.Length - raw);
                int virtualSize = section.VirtualSize > 0 ? section.VirtualSize : size;
                int mapped = Math.Min(size, virtualSize);
                if (rva > lastRva) Add("对齐间隔", (uint)lastRva, null, checked((int)(rva - lastRva)), null, false, token);
                int firstRow = rawCount;
                bool code = (section.SectionCharacteristics & SectionCharacteristics.MemExecute) != 0;
                if (code && mapped > 0)
                {
                    executableStarts.Add(rva);
                    AddCodeSection(section.Name, rva, raw, mapped, header.AddressOfEntryPoint, token);
                }
                else AddDataSection(section.Name, rva, raw, mapped, token);
                uint zeroStart = rva + (uint)mapped;
                uint end = checked(rva + (uint)virtualSize);
                foreach (uint symbol in owner.signatureNames.Keys.Where(key => key > zeroStart && key < end).Order())
                {
                    Add(section.Name, zeroStart, null, checked((int)(symbol-zeroStart)), null, false, token);
                    zeroStart = symbol;
                }
                Add(section.Name, zeroStart, null, checked((int)(end-zeroStart)), null, false, token);
                if (rawCount > firstRow) sectionDeclarations.Add((firstRow, rva, section.Name, rawCount));
                lastRva = Math.Max(lastRva, (long)rva + virtualSize);
            }
            usedStringNames = null;
            if (header.SizeOfImage > lastRva)
                Add("对齐间隔", (uint)lastRva, null, (int)(header.SizeOfImage-lastRva), null, false, token);
            int consumed = 0;
            foreach (var span in spans.Where(s => s.Offset.HasValue).OrderBy(s => s.Offset).ToArray())
            {
                var offset = span.Offset!.Value;
                Add("文件数据", null, consumed, offset - consumed, null, false, token);
                consumed = Math.Max(consumed, offset + span.Size);
            }
            Add("文件数据", null, consumed, owner.image.Length - consumed, null, false, token);
            IndexImageSpans();
            IndexImageReferences(token);
            if (MergeStringPaddingRows(token)) IndexImageSpans();
            FindPaddingRows(token);
            IndexImageVirtualTables(token);
            var rows = new List<int>();
            var functions = new List<int>();
            int sectionIndex = 0;
            for (int i = 0; i < owner.DirectoryFunctions.Count; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                int row = FindInstructionRow(owner.DirectoryFunctions[i].Rva);
                if (row < 0) continue;
                AddSectionDeclarations(owner.DirectoryFunctions[i].Rva);
                rows.Add(checked(row + rows.Count));
                functions.Add(i);
            }
            while (sectionIndex < sectionDeclarations.Count) AddSectionDeclaration();
            declarationRows = rows.ToArray();
            declarationFunctions = functions.ToArray();
            sectionHeaderRows = declarationRows.Where((_, i) => declarationFunctions[i] < 0).ToArray();

            void AddSectionDeclarations(uint throughRva)
            {
                while (sectionIndex < sectionDeclarations.Count && sectionDeclarations[sectionIndex].Rva <= throughRva)
                    AddSectionDeclaration();
            }

            void AddSectionDeclaration()
            {
                rows.Add(checked(ToDisplayRow(sectionDeclarations[sectionIndex].Row) + rows.Count));
                functions.Add(~sectionIndex++);
            }
        }

        private void IndexImageSpans()
        {
            rvaSpans = spans.Where(span => span.Rva.HasValue).ToArray();
            fileSpans = spans.Where(span => span.Offset.HasValue).OrderBy(span => span.Offset).ToArray();
        }

        private void AddDataSection(string name, uint rva, int raw, int size, CancellationToken token)
        {
            if (size == 0) return;
            byte[]? marks = null;
            foreach (uint key in owner.signatureNames.Keys)
                if (key >= rva && key - rva < size) (marks ??= new byte[size])[key-rva] = 1;
            foreach (uint key in pointerLocations.Concat(owner.ImportSlotRvas))
                if (key >= rva && (long)key-rva+8 <= size)
                {
                    marks ??= new byte[size];
                    // 保留相交的其他符号边界，避免把整个区间误标成单个指针。
                    if (marks.AsSpan((int)(key-rva)+1, 7).IndexOfAnyExcept((byte)0) < 0)
                        marks[key-rva] = 8;
                }
            if (name == ".rdata")
            {
                AddReadOnlyData(name, rva, raw, size, marks, token);
                return;
            }
            Add(name, rva, raw, size, marks, false, token);
        }

        private readonly Dictionary<uint, int> stringRows = [];

        private void AddReadOnlyData(string name, uint rva, int raw, int size, byte[]? marks, CancellationToken token)
        {
            var bytes = owner.image.AsSpan(raw, size);
            var offsets = new List<int>();
            int rawStart = 0;
            void FlushRaw(int end)
            {
                while (rawStart < end)
                {
                    offsets.Add(rawStart);
                    rawStart += Math.Min(16, end - rawStart);
                }
            }

            for (int i = 0; i < size;)
            {
                token.ThrowIfCancellationRequested();
                var mark = marks?[i] ?? 0;
                if (mark == 8)
                {
                    FlushRaw(i);
                    offsets.Add(i);
                    i += 8;
                    rawStart = i;
                    continue;
                }
                if (mark != 0) FlushRaw(i);
                int start = i;
                bool hasLetter = false;
                int characters = 0;
                while (i < size && (i == start || marks?[i] is null or 0))
                {
                    byte value = bytes[i];
                    if (value is >= 32 and <= 126 or (byte)'\t' or (byte)'\r' or (byte)'\n')
                    {
                        hasLetter |= value is >= 65 and <= 90 or >= 97 and <= 122;
                        characters++;
                        i++;
                        continue;
                    }
                    if (value < 0xC2 || Rune.DecodeFromUtf8(bytes[i..], out var rune, out int consumed) !=
                        System.Buffers.OperationStatus.Done || Rune.IsControl(rune)) break;
                    if (marks != null && marks.AsSpan(i + 1, consumed - 1).IndexOfAnyExcept((byte)0) >= 0) break;
                    hasLetter |= Rune.IsLetter(rune);
                    characters++;
                    i += consumed;
                }
                if (i == start)
                {
                    i++;
                    continue;
                }

                // 无效 UTF-8、控制字节和指针都可以隔开文本。普通二进制后的短串需更强的边界证据。
                bool knownStart = start == 0 || bytes[start - 1] == 0 || mark != 0;
                bool alignedShort = characters == 3 && ((rva + start) % 4 == 0 || mark != 0);
                bool plausible = knownStart ? characters >= 4 || alignedShort : characters >= 6;
                if (plausible && hasLetter && i < size && bytes[i] == 0 && marks?[i] is null or 0)
                {
                    FlushRaw(start);
                    offsets.Add(start);
                    uint stringRva = rva + (uint)start;
                    stringRows.Add(stringRva, i - start);
                    if (!owner.signatureNames.ContainsKey(stringRva))
                        AddStringName(stringRva, bytes[start..i]);
                    rawStart = ++i;
                }
            }
            FlushRaw(size);
            spans.Add(new(name, rva, raw, size, rawCount, offsets.Count, DataOffsets: offsets.ToArray()));
            rawCount = checked(rawCount + offsets.Count);
        }

        private void AddCodeSection(string name, uint rva, int raw, int size, int entry, CancellationToken token)
        {
            // MVID 同时覆盖内嵌函数目录与解码算法的版本变化。
            string file = Path.Combine(Workspace.Temp, "exe-image-index", $"{imageCacheKey}-{rva:X}.bin");
            if (LoadCachedCode(file, name, rva, raw, size, token)) return;
            Add(name, rva, raw, size, MarkInstructions(rva, raw, size, entry, name == ".text", token), true, token);
            byte[] lengths = spans[^1].Lengths!;
            string pending = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(System.Security.Cryptography.SHA256.HashData(lengths));
                    output.Write(lengths);
                }
                token.ThrowIfCancellationRequested();
                File.Move(pending, file, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            finally
            {
                try { File.Delete(pending); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }

        private bool LoadCachedCode(string file, string name, uint rva, int raw, int size, CancellationToken token)
        {
            try
            {
                using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                long count = input.Length - 32;
                if (count < (size + 15L) / 16 || count > size) return false;
                Span<byte> digest = stackalloc byte[32];
                input.ReadExactly(digest);
                byte[] lengths = new byte[(int)count];
                input.ReadExactly(lengths);
                if (!System.Security.Cryptography.SHA256.HashData(lengths).AsSpan().SequenceEqual(digest)) return false;
                int[] checkpoints = new int[(lengths.Length-1)/Stride+1];
                int pos = 0;
                for (int i = 0; i < lengths.Length; i++)
                {
                    if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                    if (i % Stride == 0) checkpoints[i/Stride] = pos;
                    int flags = lengths[i] & ~LengthMask;
                    int length = lengths[i] & LengthMask;
                    if (flags is not (0 or PaddingFlag or InstructionFlag) ||
                        length < 1 || length > (flags == InstructionFlag ? 15 : 16) || length > size - pos) return false;
                    pos += length;
                }
                if (pos != size) return false;
                spans.Add(new(name, rva, raw, size, rawCount, lengths.Length, lengths, checkpoints));
                rawCount = checked(rawCount + lengths.Length);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
        private byte[] MarkInstructions(uint start, int offset, int size, int entry, bool completeText, CancellationToken token)
        {
            var marks = new byte[size];
            var pending = new Stack<uint>();
            void Seed(uint rva) { if (rva >= start && rva - start < size) pending.Push(rva); }
            foreach (var function in owner.DirectoryFunctions) Seed(function.Rva);
            foreach (var range in owner.unwind) Seed(range.Start);
            foreach (var function in owner.Functions)
            {
                foreach (var branch in function.RecoveredBranchRvas) Seed(branch);
                foreach (var note in function.Annotations) Seed(note.Rva);
                foreach (var site in function.VerifiedCallerRvas) Seed(site);
            }
            Seed((uint)entry);
            var reader = new ByteArrayCodeReader(owner.image, offset, size);
            var decoder = Decoder.Create(64, reader);
            int steps = 0;
            while (pending.TryPop(out uint rva))
            {
                if ((++steps & 4095) == 0) token.ThrowIfCancellationRequested();
                reader.Position = (int)(rva - start);
                decoder.IP = rva;
                while (reader.Position < size)
                {
                    if ((++steps & 4095) == 0) token.ThrowIfCancellationRequested();
                    int i = reader.Position;
                    if (marks[i] != 0) break;
                    decoder.Decode(out var ins);
                    if (ins.IsInvalid || i + ins.Length > size || marks.AsSpan(i, ins.Length).IndexOfAnyExcept((byte)0) >= 0) break;
                    marks.AsSpan(i, ins.Length).Fill(InstructionTail);
                    marks[i] = (byte)ins.Length;
                    if (NearTarget(ins) is uint target && target >= start && target-start < size && marks[target-start] == 0)
                        pending.Push(target);
                    if (!FallsThrough(ins)) break;
                }
            }
            var bytes = owner.image.AsSpan(offset, size);
            var symbols = owner.signatureNames.Keys.Concat(pointerLocations).ToHashSet();
            MarkKnownPadding(start, marks, bytes, symbols, token);
            if (completeText) DecodeRemainingText(start, marks, bytes, symbols, reader, decoder, token);
            return marks;
        }

        private void MarkKnownPadding(uint start, Span<byte> marks, ReadOnlySpan<byte> bytes, HashSet<uint> symbols, CancellationToken token)
        {
            var directory = owner.DirectoryFunctions;
            for (int i = 1; i < directory.Count; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                uint from = directory[i - 1].EndRva, to = directory[i].Rva;
                if (from < start || to - start >= marks.Length || from >= to || (to & 15) != 0 || to - from >= 16) continue;
                int begin = (int)(from - start), end = (int)(to - start);
                var candidates = marks[begin..end];
                if (marks[end] is 0 or InstructionTail or PaddingByte || candidates.IndexOfAnyExcept((byte)0) >= 0 ||
                    bytes[begin..end].IndexOfAnyExcept((byte)0xCC) >= 0) continue;
                bool referenced = false;
                for (uint address = from; address < to; address++)
                    if (symbols.Contains(address) || owner.FindUnwind(address) != null) { referenced = true; break; }
                if (!referenced) candidates.Fill(PaddingByte);
            }
        }

        private static void DecodeRemainingText(uint start, Span<byte> marks, ReadOnlySpan<byte> bytes, HashSet<uint> symbols,
            ByteArrayCodeReader reader, Decoder decoder, CancellationToken token)
        {
            // 先保留由入口及控制流确定的边界。对间隙逐条解码，只在当前指令边界跳过 CC 串。
            for (int pos = 0, steps = 0; pos < marks.Length;)
            {
                if ((++steps & 4095) == 0) token.ThrowIfCancellationRequested();
                byte mark = marks[pos];
                if (mark != 0)
                {
                    pos += mark <= 15 ? mark : 1;
                    continue;
                }

                if (pos + 1 < marks.Length && bytes[pos] == 0xCC && bytes[pos + 1] == 0xCC &&
                    marks[pos + 1] == 0 && !symbols.Contains(start + (uint)pos))
                {
                    int end = pos + 1;
                    while (end < marks.Length && marks[end] == 0 && bytes[end] == 0xCC && !symbols.Contains(start + (uint)end)) end++;
                    if (end > pos + 1)
                    {
                        marks[pos..end].Fill(PaddingByte);
                        pos = end;
                        continue;
                    }
                }

                reader.Position = pos;
                decoder.IP = start + (uint)pos;
                decoder.Decode(out var ins);
                if (ins.IsInvalid || ins.Length > marks.Length - pos || marks.Slice(pos, ins.Length).IndexOfAnyExcept((byte)0) >= 0)
                {
                    pos++;
                    continue;
                }
                marks.Slice(pos, ins.Length).Fill(InstructionTail);
                marks[pos] = (byte)ins.Length;
                pos += ins.Length;
            }
        }

        private void Add(string name, uint? rva, int? offset, int size, byte[]? marks, bool code, CancellationToken token)
        {
            if (size <= 0) return;
            byte[]? lengths = null;
            int[]? checkpoints = null;
            int rows = offset.HasValue ? (size - 1) / 16 + 1 : 1;
            if (marks != null)
            {
                var entries = new List<byte>();
                var positions = new List<int>();
                for (int i = 0; i < size;)
                {
                    if ((entries.Count & 4095) == 0) token.ThrowIfCancellationRequested();
                    if (entries.Count % Stride == 0) positions.Add(i);
                    byte mark = marks[i];
                    int length = mark;
                    int flags = code && mark != 0 ? InstructionFlag : 0;
                    if (mark is 0 or PaddingByte)
                    {
                        length = 1;
                        while (length < 16 && i + length < size && marks[i + length] == mark) length++;
                        flags = mark == PaddingByte ? PaddingFlag : 0;
                    }
                    entries.Add((byte)(length | flags));
                    i += length;
                }
                lengths = entries.ToArray();
                checkpoints = positions.ToArray();
                rows = lengths.Length;
            }
            spans.Add(new(name, rva, offset, size, rawCount, rows, lengths, checkpoints));
            rawCount = checked(rawCount + rows);
        }

        private void FindPaddingRows(CancellationToken token)
        {
            var result = new List<HiddenRows>();
            int hiddenBefore = 0;
            foreach (var span in spans)
            {
                if (span.Rva is not uint rva || !executableStarts.Contains(rva) || span.Lengths is not { } lengths) continue;
                for (int i = 0; i < lengths.Length;)
                {
                    if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                    if ((lengths[i] & PaddingFlag) == 0) { i++; continue; }
                    int from = i++;
                    while (i < lengths.Length && (lengths[i] & PaddingFlag) != 0) i++;
                    result.Add(new(span.FirstRow + from, span.FirstRow + i, hiddenBefore));
                    hiddenBefore += i - from;
                }
            }
            hiddenRows = result.ToArray();
        }

        public int FindRva(uint rva) => FindPosition(rvaSpans, rva, file: false, requireInstruction: false);
        public int FindFileOffset(long offset) => FindPosition(fileSpans, offset, file: true, requireInstruction: false);
        public int FindInstructionRow(uint rva) => FindPosition(rvaSpans, rva, file: false, requireInstruction: true);
        internal bool IsRelocatedPointer(uint rva) => pointerLocations.Contains(rva);

        private int FindPosition(SpanIndex[] index, long address, bool file, bool requireInstruction)
        {
            var span = FindSpan(index, address, file);
            if (span == null) return -1;
            int offset = (int)(address - (file ? span.Offset!.Value : span.Rva!.Value));
            int rawRow = FindWithin(span, offset, out int rowOffset);
            if (requireInstruction && (rowOffset != offset || !IsIndexedInstruction(span, rawRow))) return -1;
            return Math.Min(ToDisplayRow(rawRow), Count - 1);
        }

        private static SpanIndex? FindSpan(SpanIndex[] index, long address, bool file)
        {
            long Start(SpanIndex span) => file ? span.Offset!.Value : span.Rva!.Value;
            int lo = 0, hi = index.Length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (Start(index[mid]) <= address) lo = mid + 1;
                else hi = mid;
            }
            if (lo == 0) return null;
            var candidate = index[lo - 1];
            int size = file ? candidate.Size : candidate.MappedSize ?? candidate.Size;
            return address - Start(candidate) < size ? candidate : null;
        }

        private static bool IsIndexedInstruction(SpanIndex span, int rawRow) =>
            span.Lengths is { } lengths && (lengths[rawRow - span.FirstRow] & InstructionFlag) != 0;

        private int ToDisplayRow(int rawRow, bool beforeDeclarations = false)
        {
            int i = LastHiddenRange(rawRow, display: false);
            int compact = rawRow;
            if (i >= 0)
            {
                var hidden = hiddenRows[i];
                compact = Math.Max(rawRow, hidden.After) - hidden.HiddenBefore - (hidden.After - hidden.First);
            }
            int lo = 0, hi = declarationRows.Length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                int anchor = declarationRows[mid] - mid;
                if (anchor < compact || !beforeDeclarations && anchor == compact) lo = mid + 1;
                else hi = mid;
            }
            return compact + lo;
        }

        private int ToRawRow(int displayRow, int precedingDeclarations)
        {
            displayRow -= precedingDeclarations;
            int i = LastHiddenRange(displayRow, display: true);
            if (i < 0) return displayRow;
            var hidden = hiddenRows[i];
            return displayRow + hidden.HiddenBefore + hidden.After - hidden.First;
        }

        private int LastHiddenRange(int row, bool display)
        {
            int lo = 0, hi = hiddenRows.Length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                var hidden = hiddenRows[mid];
                int start = display ? hidden.First - hidden.HiddenBefore : hidden.First;
                if (start <= row) lo = mid + 1;
                else hi = mid;
            }
            return lo - 1;
        }

        private static int FindWithin(SpanIndex span, int offset, out int rowOffset)
        {
            if (span.DataOffsets is { } offsets)
            {
                int index = Array.BinarySearch(offsets, offset);
                if (index < 0) index = ~index - 1;
                rowOffset = offsets[index];
                return span.FirstRow + index;
            }
            if (span.Rows == 1) { rowOffset = 0; return span.FirstRow; }
            if (span.Checkpoints == null) { rowOffset = offset / 16 * 16; return span.FirstRow + offset / 16; }
            int block = Array.BinarySearch(span.Checkpoints, offset);
            if (block < 0) block = ~block - 1;
            int row = block * Stride;
            int pos = span.Checkpoints[block];
            while (pos + (span.Lengths![row] & LengthMask) <= offset) pos += span.Lengths[row++] & LengthMask;
            rowOffset = pos;
            return span.FirstRow + row;
        }

        public IEnumerable<(int Row, uint Rva, long FileOffset, Instruction Encoding)> EnumerateInstructions(
            int startRow, bool upwards, CancellationToken token = default)
        {
            if (upwards && startRow < 0 || !upwards && startRow >= Count) yield break;
            startRow = Math.Clamp(startRow, 0, Count - 1);
            int marker = Array.BinarySearch(declarationRows, startRow);
            int declarations = marker >= 0 ? marker : ~marker;
            if (marker >= 0 && upwards)
            {
                int compact = startRow - declarations;
                while (declarations > 0 && declarationRows[declarations - 1] - (declarations - 1) == compact)
                    declarations--;
                startRow = compact + declarations - 1;
            }
            startRow = ToRawRow(startRow, declarations);
            int hiddenIndex = LastHiddenRange(startRow, display: false);
            foreach (var span in upwards ? spans.AsEnumerable().Reverse() : spans)
            {
                token.ThrowIfCancellationRequested();
                if (span.Lengths == null || span.Offset is not int raw || span.Rva is not uint start || !executableStarts.Contains(start))
                    continue;
                int row = Math.Clamp(startRow - span.FirstRow, 0, span.Rows - 1);
                if (upwards ? startRow < span.FirstRow : startRow >= span.FirstRow + span.Rows) continue;
                int block = row / Stride;
                int pos = span.Checkpoints![block];
                for (int i = block * Stride; i < row; i++) pos += span.Lengths[i] & LengthMask;
                var reader = new ByteArrayCodeReader(owner.image, raw, span.Size);
                var decoder = Decoder.Create(64, reader);
                while ((uint)row < span.Rows)
                {
                    if ((row & 4095) == 0) token.ThrowIfCancellationRequested();
                    if ((span.Lengths[row] & InstructionFlag) != 0)
                    {
                        reader.Position = pos;
                        decoder.IP = start + (uint)pos;
                        decoder.Decode(out var ins);
                        int imageRow = span.FirstRow + row;
                        if (upwards)
                            while (hiddenIndex >= 0 && hiddenRows[hiddenIndex].First > imageRow) hiddenIndex--;
                        else
                            while (hiddenIndex + 1 < hiddenRows.Length && hiddenRows[hiddenIndex + 1].First <= imageRow) hiddenIndex++;
                        int removed = hiddenIndex >= 0
                            ? hiddenRows[hiddenIndex].HiddenBefore + hiddenRows[hiddenIndex].After - hiddenRows[hiddenIndex].First
                            : 0;
                        int compact = imageRow - removed;
                        if (upwards)
                            while (declarations > 0 && declarationRows[declarations - 1] - (declarations - 1) > compact) declarations--;
                        else
                            while (declarations < declarationRows.Length && declarationRows[declarations] - declarations <= compact) declarations++;
                        yield return (compact + declarations, (uint)ins.IP, raw + pos, ins);
                    }
                    if (upwards)
                    {
                        if (--row >= 0) pos -= span.Lengths[row] & LengthMask;
                    }
                    else pos += span.Lengths[row++] & LengthMask;
                }
            }
        }
        public ClientImageRow this[int index]
        {
            get
            {
                if ((uint)index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
                int marker = Array.BinarySearch(declarationRows, index);
                if (marker >= 0)
                {
                    int declaration = declarationFunctions[marker];
                    if (declaration < 0)
                    {
                        var section = sectionDeclarations[~declaration];
                        return new(null, null, 0, section.Name, "", section.Name, null) { SectionDeclaration = section.Rva };
                    }
                    var function = owner.DirectoryFunctions[declaration];
                    int references = IncomingReferenceCount(function.Rva);
                    return new(null, null, 0, "", "", function.Name, null)
                        { FunctionDeclaration = function, ReferenceCount = references, JumpCount = IncomingJumpCount(function.Rva) };
                }
                index = ToRawRow(index, ~marker);
                var span = spans.First(s => index >= s.FirstRow && index-s.FirstRow < s.Rows);
                if (span.IsRichColumnHeader)
                    return new(null, null, 0, span.Name, "", "", null) { IsRichColumnHeader = true };
                int row = index-span.FirstRow;
                int pos = 0;
                if (span.DataOffsets is { } offsets) pos = offsets[row];
                else if (span.Checkpoints != null)
                {
                    int block = row / Stride;
                    pos = span.Checkpoints[block];
                    for (int i = block*Stride; i < row; i++) pos += span.Lengths![i] & LengthMask;
                }
                else pos = row * 16;
                int size = span.DataOffsets is { } starts ? (row + 1 < starts.Length ? starts[row + 1] : span.Size) - pos : span.Rows == 1 ? span.Size : span.Lengths != null ? span.Lengths[row] & LengthMask : Math.Min(16, span.Size-pos);
                uint? rva = span.Rva + (uint)pos;
                if (span.Offset is not int raw)
                {
                    var symbol = DataSymbolAt(rva);
                    string zeroes = $"零填充 · {span.Size:N0} 字节";
                    return new(rva, null, span.Size, span.Name, "",
                        span.Name == "对齐间隔" ? $"对齐间隔 · {span.Size:N0} 字节" : DisplayData(symbol, zeroes), null)
                    {
                        DataSymbol = symbol,
                        DataValue = symbol.HasValue ? zeroes : null,
                        ReferenceCount = span.Name == "对齐间隔" || rva == null ? null : DataReferenceCount(rva.Value, span.Size, symbol.HasValue)
                    };
                }
                int offset = raw + pos;
                var bytes = owner.image.AsSpan(offset, size);
                string hex = Convert.ToHexString(bytes);
                if (span.Lengths != null && (span.Lengths[row] & InstructionFlag) != 0)
                {
                    var decoder = Decoder.Create(64, new ByteArrayCodeReader(owner.image, offset, size));
                    decoder.IP = rva!.Value;
                    decoder.Decode(out var ins);
                    uint? target = NearTarget(ins);
                    var instruction = new ClientFunctionInstruction(rva.Value, offset, hex, ins.ToString(), ins.FlowControl.ToString(),
                        target, FallsThrough(ins) ? (uint)ins.NextIP : null)
                    {
                        Encoding = ins, ConstantOffsets = decoder.GetConstantOffsets(in ins),
                        HasLocalBranchTarget = target.HasValue && ins.FlowControl != FlowControl.Call &&
                            owner.FindFunction(rva.Value) is { } fn && target >= fn.Rva && target < fn.EndRva
                    };
                    int count = IncomingReferenceCount(rva.Value);
                    return new(rva, offset, size, span.Name, hex, instruction.Text, instruction)
                    {
                        ReferenceCount = count > 0 && !HasFunctionDeclaration(index) ? count : null,
                        JumpCount = HasFunctionDeclaration(index) ? 0 : IncomingJumpCount(rva.Value)
                    };
                }
                bool isHeader = span.Name == "HEADER";
                ClientImageField? dataField = null;
                ClientRichHeaderEntry? richEntry = null;
                ClientFunctionInstruction? dosInstruction = null;
                string? note = null;
                bool ascii = false;
                string? literal = null;
                string text;
                if (isHeader && fields.TryGetValue(offset, out var field) && field.Size == size)
                {
                    dataField = DescribeField(bytes, field.Name);
                    note = field.Note ?? GetFieldNote(field.Name);
                    if (field.Name == "TimeDateStamp" && coffTimestamp is { } date)
                    {
                        note = $"COFF 时间戳 · 北京时间 · 原始值 {dataField.Value}";
                        dataField = dataField with { Value = date };
                    }
                    text = $"{dataField.Name} = {dataField.Value}";
                }
                else if (isHeader && headerBlocks.TryGetValue(offset, out var block))
                {
                    (text, note, ascii) = (block.Text, block.Note, block.Ascii);
                    richEntry = block.RichEntry;
                    dosInstruction = block.DosInstruction;
                }
                else
                {
                    ascii = true;
                    if (span.DataOffsets != null && rva is uint start && stringRows.TryGetValue(start, out int textLength))
                        literal = DecodeDisplayString(bytes[..textLength]);
                    text = literal ?? FormatAscii(bytes);
                }
                uint? pointerTarget = null;
                ClientInstructionToken? importValue = null;
                if (rva is uint location && size == 8 && !isHeader)
                {
                    if (pointerLocations.Contains(location))
                    {
                        ascii = false;
                        ulong va = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
                        pointerTarget = MappedPointerTarget(va);
                        text = $"指针 0x{va:X}";
                    }
                    if (owner.FindImportSlot(location) is { } import)
                    {
                        ascii = false;
                        ulong value = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
                        importValue = import.DescribeInitialValue(value) ?? new($"0x{value:X}",
                            pointerTarget.HasValue ? ClientInstructionTokenKind.Address : ClientInstructionTokenKind.Number, pointerTarget);
                        pointerTarget = importValue.Value.AddressRva;
                    }
                }
                if (!ascii) literal = null;
                var dataSymbol = isHeader ? null : DataSymbolAt(rva);
                var result = new ClientImageRow(rva, offset, span.MappedSize ?? size, span.Name, hex, text, null, dataField, note, ascii)
                {
                    StartsRegion = isHeader && offset == 0,
                    PointerTargetRva = pointerTarget,
                    PointerString = pointerTarget is uint destination ? ReadIndexedString(destination) : null,
                    ImportInitialValue = importValue,
                    DataSymbol = dataSymbol,
                    DataValue = dataSymbol.HasValue ? text : null,
                    IsStringLiteral = literal != null,
                    VirtualTable = rva.HasValue ? imageVirtualTables.GetValueOrDefault(rva.Value) : null,
                    VirtualSlot = rva.HasValue ? imageVirtualSlots.GetValueOrDefault(rva.Value) : null,
                    ReferenceCount = !isHeader && rva is uint targetRva
                        ? DataReferenceCount(targetRva, size, importValue.HasValue || pointerLocations.Contains(targetRva) || stringRows.ContainsKey(targetRva) ||
                            owner.signatureNames.ContainsKey(targetRva)) : null,
                    RichEntry = richEntry,
                    DosInstruction = dosInstruction
                };
                text = owner.FormatImagePointer(result) is { } pointerTokens
                    ? string.Concat(pointerTokens.Select(token => token.Text)) : literal ?? DisplayData(dataSymbol, text);
                if (note != null) text += $"  ; {note}";
                return result with { Text = text };
            }
        }

        private int? DataReferenceCount(uint rva, int length, bool known)
        {
            int count = IncomingReferencesIn(rva, length);
            return known || count != 0 ? count : null;
        }

        private bool HasFunctionDeclaration(int rawRow)
        {
            int marker = Array.BinarySearch(declarationRows, ToDisplayRow(rawRow) - 1);
            return marker >= 0 && declarationFunctions[marker] >= 0;
        }

        private int AddDosStubBlocks(int end)
        {
            const int start = 0x40;
            var stub = owner.image.AsSpan(start, end - start);
            ReadOnlySpan<byte> program = [0x0E, 0x1F, 0xBA, 0x0E, 0x00, 0xB4, 0x09, 0xCD, 0x21, 0xB8, 0x01, 0x4C, 0xCD, 0x21];
            ReadOnlySpan<byte> message = "This program cannot be run in DOS mode."u8;
            if (!stub.StartsWith(program) || !stub[program.Length..].StartsWith(message)) return start;

            string[] notes =
            [
                "将代码段寄存器 CS 压栈",
                "将 CS 的值弹入 DS，使数据段与代码段相同",
                "设置提示字符串的段内偏移，DS:DX 指向提示文本",
                "选择 DOS 的字符串输出服务",
                "输出 DS:DX 指向的字符串，遇到 $ 结束",
                "选择 DOS 的进程退出服务，退出码为 1",
                "结束 DOS 程序并返回退出码 1"
            ];
            var reader = new ByteArrayCodeReader(owner.image, start, program.Length);
            var decoder = Decoder.Create(16, reader);
            for (int line = 0; reader.CanReadByte; line++)
            {
                int offset = start + reader.Position;
                decoder.IP = (uint)offset;
                decoder.Decode(out var instruction);
                string hex = Convert.ToHexString(owner.image.AsSpan(offset, instruction.Length));
                var row = new ClientFunctionInstruction((uint)offset, offset, hex, instruction.ToString(),
                    instruction.FlowControl.ToString(), null, null)
                {
                    Encoding = instruction,
                    ConstantOffsets = decoder.GetConstantOffsets(in instruction)
                };
                string text = string.Concat(owner.FormatDosInstruction(row).Select(token => token.Text));
                headerBlocks[offset] = new(instruction.Length, text, notes[line], DosInstruction: row);
            }

            int messageStart = start + program.Length;
            int length = message.Length;
            if (stub[(program.Length + length)..].StartsWith("\r\r\n$"u8)) length += 4;
            headerBlocks[messageStart] = new(length, System.Text.Encoding.ASCII.GetString(message), "DOS 提示文本", Ascii: true);
            return messageStart + length;
        }

        private void AddRichBlocks(int start, int end)
        {
            uint Read(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(owner.image.AsSpan(offset));
            for (int rich = end - 8; rich >= start; rich -= 4)
            {
                if (Read(rich) != 0x68636952) continue;
                uint key = Read(rich + 4);
                for (int dans = rich - 16; dans >= start; dans -= 8)
                {
                    if ((Read(dans) ^ key) != 0x536E6144 || Read(dans+4) != key || Read(dans+8) != key || Read(dans+12) != key) continue;
                    AddUnknown(start, dans);
                    // 校验和覆盖 DanS 之前的字节（跳过 e_lfanew）和解码后的工具记录。
                    uint checksum = (uint)dans;
                    for (int pos = 0; pos < dans; pos++)
                        if (pos is < 0x3C or >= 0x40)
                            checksum = unchecked(checksum + BitOperations.RotateLeft((uint)owner.image[pos], pos));
                    var builds = new HashSet<ushort>();
                    for (int pos = dans + 16; pos < rich; pos += 8)
                    {
                        uint id = Read(pos) ^ key, count = Read(pos + 4) ^ key;
                        var entry = ClientRichHeaderEntry.Decode(id, count);
                        if (entry.Build != 0) builds.Add(entry.Build);
                        checksum = unchecked(checksum + BitOperations.RotateLeft(id, (int)(count & 31)));
                        string text = $"{entry.Tool ?? "Unknown"}  0x{id:X8}  ID 0x{entry.ProductId:X4}  Build {entry.Build}  × {count}";
                        if (entry.ToolVersion is { } version) text += "  " + version;
                        if (entry.VisualStudio is { } studio) text += "  " + studio;
                        headerBlocks[pos] = new(8, text, RichEntry: entry);
                    }
                    int recordCount = (rich - dans - 16) / 8;
                    headerBlocks[dans] = new(16, $"DanS · Rich Header · {rich + 8 - dans} 字节 · {recordCount} 条记录 · {builds.Count} 个构建",
                        HasRichColumnHeader: recordCount > 0);
                    string footer = $"Rich · XOR 0x{key:X8}";
                    if (checksum != key) footer += $" · 校验不符，重算值 0x{checksum:X8}";
                    headerBlocks[rich] = new(8, footer);
                    AddUnknown(rich + 8, end);
                    return;
                }
            }
            AddUnknown(start, end);

            void AddUnknown(int first, int limit)
            {
                if (limit <= first) return;
                bool zero = owner.image.AsSpan(first, limit-first).IndexOfAnyExcept((byte)0) < 0;
                headerBlocks[first] = new(limit - first, zero ? $"零填充 · {limit - first:N0} 字节" :
                    FormatAscii(owner.image.AsSpan(first, limit - first)), Ascii: !zero);
            }
        }

        private static string FormatAscii(ReadOnlySpan<byte> bytes)
        {
            Span<char> text = bytes.Length <= 256 ? stackalloc char[bytes.Length] : new char[bytes.Length];
            for (int i = 0; i < bytes.Length; i++)
                text[i] = bytes[i] is >= 32 and <= 126 ? (char)bytes[i] : '.';
            return new string(text);
        }

        private ClientInstructionToken? DataSymbolAt(uint? rva) =>
            rva is uint key && owner.signatureNames.TryGetValue(key, out var names)
                ? new(names[0], owner.signatureSymbolKinds[key], key)
                : rva is uint start && (owner.FindImportSlot(start)?.Name ?? GeneratedStringName(start)) is { } label
                    ? new(label, ClientInstructionTokenKind.StaticSymbol, start) : null;

        private static string DisplayData(ClientInstructionToken? symbol, string value) =>
            symbol is { } label ? $"{label.Text}  {value}" : value;

        internal string? ReadIndexedString(uint rva)
        {
            if (!stringRows.TryGetValue(rva, out int length) || !owner.Map(rva, false, out int raw, out int available) ||
                length >= available) return null;
            return DecodeDisplayString(owner.image.AsSpan(raw, length));
        }

        private static ClientImageField DescribeField(ReadOnlySpan<byte> bytes, string name)
        {
            if (name.EndsWith(".Name", StringComparison.Ordinal))
                return new("char[8]", name, System.Text.Encoding.ASCII.GetString(bytes).TrimEnd('\0'));
            if (name.StartsWith("e_res", StringComparison.Ordinal))
                return new($"uint16[{bytes.Length / 2}]", name, bytes.IndexOfAnyExcept((byte)0) < 0 ? "{0}" : Convert.ToHexString(bytes));
            ulong value = bytes.Length switch
            {
                1 => bytes[0], 2 => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
                4 => BinaryPrimitives.ReadUInt32LittleEndian(bytes), 8 => BinaryPrimitives.ReadUInt64LittleEndian(bytes),
                _ => 0
            };
            string literal = name is "e_cblp" or "e_cp" or "e_crlc" or "e_cparhdr" or "e_minalloc" or "e_ovno"
                ? $"{value}" : $"0x{value:X}";
            return new($"uint{bytes.Length * 8}", name, literal);
        }

        private string? GetFieldNote(string name)
        {
            if (fieldNotes.TryGetValue(name.Split(' ')[0], out var note)) return note;
            int dot = name.LastIndexOf('.');
            if (dot < 0) return name switch
            {
                "Win32VersionValue" => "保留字段，应为 0",
                "LoaderFlags" => "保留的加载器标志，应为 0",
                _ => null
            };
            return name[(dot + 1)..] switch
            {
                "RVA" => $"{name[..dot]} 数据目录的 RVA",
                "FileOffset" => $"{name[..dot]} 数据目录的文件偏移",
                "Size" => $"{name[..dot]} 数据目录的字节数",
                "Name" => "节名称",
                "VirtualSize" => "节在镜像中的实际字节数",
                "VirtualAddress" => "节起点的 RVA",
                "SizeOfRawData" => "节原始数据对齐后的字节数",
                "PointerToRawData" => "节原始数据的文件偏移",
                "PointerToRelocations" => "节 COFF 重定位记录的文件偏移",
                "PointerToLinenumbers" => "节 COFF 行号记录的文件偏移",
                "NumberOfRelocations" => "节 COFF 重定位记录数",
                "NumberOfLinenumbers" => "节 COFF 行号记录数",
                "Characteristics" => "节类型、访问权限及其他特征标志",
                _ => null
            };
        }

        private void AddHeaderFields(PEHeaders h)
        {
            void Field(int pos, int size, string name, string? note = null) => fields[pos] = (size, name, note);
            int DosWord(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(owner.image.AsSpan(offset, 2));
            int dosHeaderBytes = DosWord(8) * 16;
            int codeSegmentOffset = DosWord(22) * 16;
            int instructionOffset = DosWord(20);
            int entryOffset = dosHeaderBytes + codeSegmentOffset + instructionOffset;
            int relocationCount = DosWord(6);
            Field(0, 2, "e_magic (MZ)", "MZ 可执行文件签名");
            Field(2, 2, "e_cblp", "DOS 程序最后一页的字节数，0 表示整页");
            Field(4, 2, "e_cp", "DOS 程序占用的页数，每页 512 字节");
            Field(6, 2, "e_crlc", relocationCount == 0 ? "DOS 程序没有重定位项" : "DOS 重定位表的项数");
            Field(8, 2, "e_cparhdr", $"DOS 文件头长度，每段 16 字节，共 {dosHeaderBytes} 字节");
            Field(10, 2, "e_minalloc", "加载 DOS 程序所需的最少额外内存段数，每段 16 字节");
            Field(12, 2, "e_maxalloc", "DOS 程序请求的最多额外内存段数，每段 16 字节");
            Field(14, 2, "e_ss", $"初始栈段相对加载模块起点的偏移为 {DosWord(14) * 16} 字节");
            Field(16, 2, "e_sp", $"初始栈指针在栈段内的偏移为 {DosWord(16)} 字节");
            Field(18, 2, "e_csum", "DOS MZ 格式的校验和字段");
            Field(20, 2, "e_ip", $"初始指令在代码段内的偏移为 {instructionOffset} 字节，DOS 入口文件偏移为 0x{entryOffset:X}");
            Field(22, 2, "e_cs", $"初始代码段相对加载模块起点的偏移为 {codeSegmentOffset} 字节");
            Field(24, 2, "e_lfarlc", relocationCount == 0 ? "DOS 重定位表的名义文件偏移" : "DOS 重定位表的文件偏移");
            Field(26, 2, "e_ovno", "DOS 覆盖模块编号，0 表示主模块");
            Field(28, 8, "e_res", "保留字");
            Field(36, 2, "e_oemid", "OEM 标识，决定 e_oeminfo 的解释方式");
            Field(38, 2, "e_oeminfo", "由 e_oemid 指定的 OEM 信息");
            Field(40, 16, "e_res2[0..7]", "保留字");
            Field(56, 4, "e_res2[8..9]", "保留字");
            Field(60, 4, "e_lfanew", "Windows PE 签名的文件偏移");
            int c = h.CoffHeaderStartOffset;
            Field(c-4, 4, "Signature (PE)");
            void Layout(int pos, params (int Size,string Name)[] layout)
            {
                foreach (var (size, name) in layout) { Field(pos, size, name); pos += size; }
            }
            Layout(c, (2,"Machine"),(2,"NumberOfSections"),(4,"TimeDateStamp"),(4,"PointerToSymbolTable"),
                (4,"NumberOfSymbols"),(2,"SizeOfOptionalHeader"),(2,"Characteristics"));
            int p = h.PEHeaderStartOffset;
            Layout(p,(2,"Magic"),(1,"MajorLinkerVersion"),(1,"MinorLinkerVersion"),(4,"SizeOfCode"),(4,"SizeOfInitializedData"),
                (4,"SizeOfUninitializedData"),(4,"AddressOfEntryPoint"),(4,"BaseOfCode"),(8,"ImageBase"),(4,"SectionAlignment"),
                (4,"FileAlignment"),(2,"MajorOperatingSystemVersion"),(2,"MinorOperatingSystemVersion"),(2,"MajorImageVersion"),
                (2,"MinorImageVersion"),(2,"MajorSubsystemVersion"),(2,"MinorSubsystemVersion"),(4,"Win32VersionValue"),
                (4,"SizeOfImage"),(4,"SizeOfHeaders"),(4,"CheckSum"),(2,"Subsystem"),(2,"DllCharacteristics"),
                (8,"SizeOfStackReserve"),(8,"SizeOfStackCommit"),(8,"SizeOfHeapReserve"),(8,"SizeOfHeapCommit"),
                (4,"LoaderFlags"),(4,"NumberOfRvaAndSizes"));
            string[] directories = ["Export","Import","Resource","Exception","Certificate","BaseRelocation","Debug","Architecture",
                "GlobalPtr","TLS","LoadConfig","BoundImport","IAT","DelayImport","CLR","Reserved"];
            int dirCount = Math.Min(directories.Length, Math.Min(h.PEHeader!.NumberOfRvaAndSizes, (h.CoffHeader.SizeOfOptionalHeader-112)/8));
            for (int i = 0; i < dirCount; i++)
                Layout(p + 112 + 8*i, (4,directories[i] + (i == 4 ? ".FileOffset" : ".RVA")), (4,directories[i] + ".Size"));
            int sectionPos = p + h.CoffHeader.SizeOfOptionalHeader;
            foreach (var section in h.SectionHeaders)
            {
                string key = section.Name + ".";
                Layout(sectionPos,(8,key+"Name"),(4,key+"VirtualSize"),(4,key+"VirtualAddress"),(4,key+"SizeOfRawData"),
                    (4,key+"PointerToRawData"),(4,key+"PointerToRelocations"),(4,key+"PointerToLinenumbers"),
                    (2,key+"NumberOfRelocations"),(2,key+"NumberOfLinenumbers"),(4,key+"Characteristics"));
                sectionPos += 40;
            }
        }
    }
}

