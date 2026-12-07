using System.Security.Cryptography;

namespace FFXIVPatchParser;

public sealed record PatchFileSystemScanResult(IReadOnlyList<SqPackFileSystemEntry> Entries, string Summary)
{
    public IReadOnlySet<SqPackFileSystemEntry> ConfirmedChanges { get; init; } = new HashSet<SqPackFileSystemEntry>();
}

public static class PatchFileSystemScanner
{
    private const string Prefix = "game/sqpack/";

    public static PatchFileSystemScanResult Scan(LocalGameSource source, LoadedPatch patch, IEnumerable<string> archives,
        CancellationToken token = default, IProgress<string>? progress = null, string? originDirectory = null)
    {
        var targets = patch.Resources.Where(row => row.Path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(row => row.Path[Prefix.Length..], StringComparer.OrdinalIgnoreCase);
        var paths = archives.ToArray();
        var entries = new List<SqPackFileSystemEntry>();
        var skipped = new List<string>();
        var unreadable = 0;
        var unverifiedOrigins = 0;
        var equal = 0;
        var confirmed = new HashSet<SqPackFileSystemEntry>();
        var digests = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        LocalGameSource? OpenOrigin()
        {
            if (string.IsNullOrWhiteSpace(originDirectory)) return null;
            try { return new LocalGameSource(originDirectory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                unverifiedOrigins++;
                return null;
            }
        }
        using var origin = OpenOrigin();
        IReadOnlyList<SqPackFileSystemContainer>? origins = null;
        try { origins = origin?.ListFileSystemContainers(token); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            unverifiedOrigins++;
        }
        var containers = source.ListFileSystemContainers(token).ToDictionary(row => row.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, target) in targets)
        {
            token.ThrowIfCancellationRequested();
            var suffix = id.LastIndexOf(".win32.dat", StringComparison.OrdinalIgnoreCase);
            if (suffix < 0) continue;
            if (!containers.ContainsKey(id)) { skipped.Add(id + " 缺少目标索引条目"); continue; }
            try
            {
                var indexed = source.EnumerateFileSystemEntries(id, token);
                var datPath = Workspace.Within(source.SqPackPath, id);
                using var dat = File.OpenRead(datPath);
                using var header = new BinaryReader(dat);
                var packPrefix = id[..(suffix + ".win32".Length)];
                var hasIndexDigest = targets.ContainsKey(packPrefix + ".index");
                if (!hasIndexDigest)
                {
                    progress?.Report("校验缺少索引摘要的目标容器：" + id);
                    Verify(datPath, target.ResultMd5);
                }
                Dictionary<(bool, ulong), List<SqPackFileSystemEntry>>? old = null;
                if (origin != null && origins != null)
                {
                    try
                    {
                        // 只校验正在比对的容器和索引，同一文件在一次扫描中只计算一次摘要。
                        Verify(datPath, target.ResultMd5);
                        foreach (var ext in new[] { ".index", ".index2" })
                        {
                            var key = packPrefix + ext;
                            var oldIndex = Workspace.Within(origin.SqPackPath, key);
                            if (targets.TryGetValue(key, out var index)) Verify(oldIndex, index.OriginMd5);
                            else
                            {
                                var currentIndex = Workspace.Within(source.SqPackPath, key);
                                if (!File.Exists(oldIndex) && !File.Exists(currentIndex) && ext == ".index2") continue;
                                Verify(oldIndex, Digest(currentIndex));
                            }
                        }
                        old = origins.Where(row => row.Id.StartsWith(packPrefix + ".dat", StringComparison.OrdinalIgnoreCase))
                            .SelectMany(row => origin.EnumerateFileSystemEntries(row.Id, token))
                            .GroupBy(entry => (entry.IsIndex2, entry.Hash)).ToDictionary(group => group.Key, group => group.ToList());
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        unverifiedOrigins++;
                    }
                }
                var ranges = PatchMediaScanner.ReadRanges(source, patch, paths, [target.Category], token, progress,
                    id, verifyContainers: false, skippedContainers: skipped, ignoreSourceCopies: old == null, targetContainerVerified: !hasIndexDigest);
                if (!ranges.ContainsKey(id)) continue;
                for (var first = 0; first < indexed.Count;)
                {
                    token.ThrowIfCancellationRequested();
                    var start = indexed[first].Offset;
                    var next = first + 1;
                    while (next < indexed.Count && indexed[next].Offset == start) next++;
                    var end = next < indexed.Count ? indexed[next].Offset : dat.Length;
                    if (PatchMediaScanner.Overlaps(ranges, id, start, end))
                    {
                        dat.Position = start;
                        var headerLength = header.ReadUInt32();
                        var type = header.ReadUInt32();
                        if (headerLength < 24 || headerLength > end - start || type is < 1 or > 4)
                        {
                            unreadable += next - first;
                            first = next;
                            continue;
                        }
                        if (type == 1 || type == 2 && !StandardDataOverlaps(header, start, end, headerLength, ranges, id, token))
                        {
                            first = next;
                            continue;
                        }
                        for (var i = first; i < next; i++)
                        {
                            var entry = indexed[i];
                            if (old != null && old.TryGetValue((entry.IsIndex2, entry.Hash), out var matches) &&
                                matches.Count == 1 && targets.TryGetValue(matches[0].Container, out var previous))
                            {
                                try
                                {
                                    Verify(Workspace.Within(origin!.SqPackPath, matches[0].Container), previous.OriginMd5);
                                    if (SameBytes(source, entry, origin, matches[0], token)) { equal++; continue; }
                                    confirmed.Add(entry);
                                }
                                catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
                                {
                                    unreadable++;
                                }
                            }
                            entries.Add(entry);
                        }
                    }
                    first = next;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
            {
                skipped.Add(id + "（" + ex.Message + "）");
            }
        }
        var summary = $"目标索引中有 {entries.Count:N0} 个资源落在补丁写入范围内，其中 {confirmed.Count:N0} 个已核实解码内容变化，其余为候选，可能包含目标内复制、重新压缩或填充。";
        if (unverifiedOrigins > 0) summary += " 部分旧版或目标文件缺少匹配的摘要，相应资源仅列为候选。";
        if (equal > 0) summary += $" 已排除 {equal:N0} 个解码内容相同的资源。";
        if (unreadable > 0) summary += $" 有 {unreadable:N0} 个资源无法完整校验。";
        if (skipped.Count > 0) summary += $" 跳过 {skipped.Count:N0} 个容器，首项为 {skipped[0]}。";
        summary += " 仅列目标容器内的写入范围，删除和仅变更索引的条目未计入。";
        return new(entries, summary) { ConfirmedChanges = confirmed };

        void Verify(string path, string expected)
        {
            if (!Digest(path).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("版本摘要不匹配：" + Path.GetFileName(path));
        }

        string Digest(string path)
        {
            if (digests.TryGetValue(path, out var cached)) return cached;
            using var file = File.OpenRead(path);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            var buffer = new byte[1024 * 1024];
            int n;
            while ((n = file.Read(buffer)) != 0)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, n);
            }
            var digest = Convert.ToHexString(hash.GetHashAndReset());
            digests.Add(path, digest);
            return digest;
        }
    }

    private static bool StandardDataOverlaps(BinaryReader reader, long start, long end, uint header,
        Dictionary<string, IReadOnlyList<VcdiffRanges.Range>> ranges, string id, CancellationToken token)
    {
        var stream = reader.BaseStream;
        stream.Position = start + 20;
        var count = reader.ReadUInt32();
        var tableLength = 24L + count * 8L;
        if (tableLength > header) throw new InvalidDataException("标准资源块表越界。");
        if (PatchMediaScanner.Overlaps(ranges, id, start, start + tableLength)) return true;
        for (var i = 0u; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            stream.Position = start + 24L + 8L * i;
            var block = start + header + reader.ReadUInt32();
            var stored = reader.ReadUInt16();
            var declared = reader.ReadUInt16();
            if (block > end - 16) throw new InvalidDataException("标准资源数据块越界。");
            if (stored > 0 && !PatchMediaScanner.Overlaps(ranges, id, block, block + stored)) continue;
            stream.Position = block;
            var blockHeader = reader.ReadUInt32();
            reader.ReadUInt32();
            var compressed = reader.ReadUInt32();
            var raw = reader.ReadUInt32();
            var used = block + blockHeader + (compressed == 32000 ? raw : compressed);
            if (blockHeader < 16 || raw != declared || used > end)
                throw new InvalidDataException("标准资源块长度与索引不符。");
            if (PatchMediaScanner.Overlaps(ranges, id, block, used)) return true;
        }
        return false;
    }

    internal static bool SameBytes(LocalGameSource target, SqPackFileSystemEntry entry, LocalGameSource origin,
        SqPackFileSystemEntry previous, CancellationToken token)
    {
        long offset = 0;
        while (true)
        {
            var left = target.ReadFileSystemFile(entry, 1048576, token, offset);
            var right = origin.ReadFileSystemFile(previous, 1048576, token, offset);
            if (left.Size != right.Size || !left.Bytes.AsSpan().SequenceEqual(right.Bytes)) return false;
            offset += left.Bytes.Length;
            if (offset >= left.Size) return true;
            if (left.Bytes.Length == 0) throw new EndOfStreamException();
        }
    }
}
