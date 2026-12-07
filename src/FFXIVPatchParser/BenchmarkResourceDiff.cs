namespace FFXIVPatchParser;

public enum BenchmarkAssetKind { File, Image, Model, Audio }
public enum BenchmarkAssetChange { Added, Removed, Modified, Unresolved }
public sealed record BenchmarkAssetDiff(string Path, BenchmarkAssetChange Change, BenchmarkAssetKind Kind,
    SqPackFileSystemEntry? Target = null)
{
    public string ChangeLabel => Change switch
    {
        BenchmarkAssetChange.Added => "新增", BenchmarkAssetChange.Removed => "移除",
        BenchmarkAssetChange.Modified => "修改", _ => "待核对"
    };
    public string TreePath => ChangeLabel + "/" + Path;
}

public sealed record BenchmarkResourceGroup(string Name, SqPackFileSystemContainer[] Baseline,
    SqPackFileSystemContainer[] Target)
{
    public bool IsGame => Baseline.Length == 0 && Target.Length == 0;
}

public static class BenchmarkResourceDiff
{
    public static IReadOnlyList<BenchmarkResourceGroup> Groups(LocalGameSource baseline, LocalGameSource benchmark,
        CancellationToken token)
    {
        static string Key(SqPackFileSystemContainer c) => c.Repository + "/" + c.Category;
        var before = baseline.ListFileSystemContainers(token).ToLookup(Key);
        var after = benchmark.ListFileSystemContainers(token).ToLookup(Key);
        return [new("game", [], []), .. before.Select(g => g.Key).Union(after.Select(g => g.Key))
            .Order(StringComparer.Ordinal).Select(k => new BenchmarkResourceGroup("SqPack/" + k, before[k].ToArray(), after[k].ToArray()))];
    }

    public static IReadOnlyList<BenchmarkAssetDiff> Read(LocalGameSource baseline, LocalGameSource benchmark,
        BenchmarkResourceGroup group, CancellationToken token)
    {
        if (group.IsGame) return GameFiles(baseline, benchmark, token);
        var before = group.Baseline.SelectMany(c => baseline.EnumerateFileSystemEntries(c.Id, token)).ToArray();
        var oldSplit = before.Where(e => !e.IsIndex2).ToLookup(e => e.Hash);
        var oldFull = before.Where(e => e.FullPathHash.HasValue).ToLookup(e => e.FullPathHash!.Value);
        var matched = new HashSet<SqPackFileSystemEntry>();
        var result = new List<BenchmarkAssetDiff>();
        using var oldFiles = new ArchiveReaders(baseline);
        using var newFiles = new ArchiveReaders(benchmark);
        foreach (var container in group.Target)
        foreach (var e in benchmark.EnumerateFileSystemEntries(container.Id, token))
        {
            token.ThrowIfCancellationRequested();
            var candidates = !e.IsIndex2 ? oldSplit[e.Hash] : [];
            if (e.FullPathHash is uint hash)
            {
                candidates = candidates.Where(o => !o.FullPathHash.HasValue || o.FullPathHash == hash);
                if (!candidates.Any()) candidates = oldFull[hash].Where(o => e.IsIndex2 || o.IsIndex2);
            }
            var previous = candidates.Where(o => e.KnownPath == null || o.KnownPath == null ||
                e.KnownPath.Equals(o.KnownPath, StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach (var o in previous) matched.Add(o);
            var change = BenchmarkAssetChange.Added;
            var path = e.KnownPath ?? previous.FirstOrDefault().KnownPath ?? e.Path;
            try
            {
                var right = newFiles.Header(e);
                if (previous.Length == 1)
                {
                    var old = previous[0];
                    var left = oldFiles.Header(old);
                    if (left.Type == right.Type && left.Size == right.Size &&
                        (oldFiles.PackedEquals(old, left, newFiles, e, right, token) ||
                         PatchFileSystemScanner.SameBytes(benchmark, e, baseline, old, token))) continue;
                    change = BenchmarkAssetChange.Modified;
                }
                else if (previous.Length > 1) change = BenchmarkAssetChange.Unresolved;
                result.Add(new(path, change, newFiles.Kind(e, right, path, token), e));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
            {
                result.Add(new(path, BenchmarkAssetChange.Unresolved, KindByPath(path), e));
            }
        }
        foreach (var old in before)
        {
            token.ThrowIfCancellationRequested();
            if (matched.Contains(old)) continue;
            try { result.Add(new(old.Path, BenchmarkAssetChange.Removed, oldFiles.Kind(old, oldFiles.Header(old), old.Path, token))); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
            { result.Add(new(old.Path, BenchmarkAssetChange.Unresolved, KindByPath(old.Path))); }
        }
        return result;
    }

    private static BenchmarkAssetKind KindByPath(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".tex" or ".atex" => BenchmarkAssetKind.Image, ".mdl" => BenchmarkAssetKind.Model,
        ".scd" => BenchmarkAssetKind.Audio, _ => BenchmarkAssetKind.File
    };

    private sealed class ArchiveReaders(LocalGameSource source) : IDisposable
    {
        private readonly Dictionary<string, BinaryReader> files = new(StringComparer.OrdinalIgnoreCase);
        private readonly byte[] buffer = new byte[65536];
        private BinaryReader Reader(SqPackFileSystemEntry e)
        {
            if (!files.TryGetValue(e.Container, out var file))
                files.Add(e.Container, file = new(File.OpenRead(Workspace.Within(source.SqPackPath, e.Container))));
            file.BaseStream.Position = e.Offset;
            return file;
        }

        internal (uint Type, uint Size, long StoredSize) Header(SqPackFileSystemEntry e)
        {
            var r = Reader(e);
            var header = r.ReadUInt32();
            var type = r.ReadUInt32();
            var size = r.ReadUInt32();
            r.ReadUInt32();
            var stored = header + 128L * r.ReadUInt32();
            if (header < 24 || type is < 1 or > 4 || stored > r.BaseStream.Length - e.Offset)
                throw new InvalidDataException("资源头长度超出容器范围。");
            return (type, size, stored);
        }

        internal bool PackedEquals(SqPackFileSystemEntry old, (uint Type, uint Size, long StoredSize) left,
            ArchiveReaders newer, SqPackFileSystemEntry current, (uint Type, uint Size, long StoredSize) right, CancellationToken token)
        {
            if (left.StoredSize != right.StoredSize) return false;
            return EqualStreams(Reader(old).BaseStream, newer.Reader(current).BaseStream, left.StoredSize, buffer, newer.buffer, token);
        }

        internal BenchmarkAssetKind Kind(SqPackFileSystemEntry e, (uint Type, uint Size, long StoredSize) h, string path, CancellationToken token)
        {
            if (h.Type == 4) return BenchmarkAssetKind.Image;
            if (h.Type == 3) return BenchmarkAssetKind.Model;
            var named = KindByPath(path);
            if (named != BenchmarkAssetKind.File || e.KnownPath != null || h.Type != 2 || h.Size < 8) return named;
            var r = Reader(e);
            var header = r.ReadUInt32();
            using var prefix = new MemoryStream(8);
            LocalGameSource.CopyFileSystemStandard(r, e.Offset, header, h.Size, 0, 8, prefix, token);
            return prefix.GetBuffer().AsSpan(0, 8).SequenceEqual("SEDBSSCF"u8) ? BenchmarkAssetKind.Audio : BenchmarkAssetKind.File;
        }

        public void Dispose() { foreach (var file in files.Values) file.Dispose(); }
    }

    private static bool EqualStreams(Stream left, Stream right, long count, byte[] a, byte[] b, CancellationToken token)
    {
        while (count > 0)
        {
            token.ThrowIfCancellationRequested();
            var length = (int)Math.Min(count, a.Length);
            left.ReadExactly(a, 0, length);
            right.ReadExactly(b, 0, length);
            if (!a.AsSpan(0, length).SequenceEqual(b.AsSpan(0, length))) return false;
            count -= length;
        }
        return true;
    }

    private static List<BenchmarkAssetDiff> GameFiles(LocalGameSource baseline, LocalGameSource benchmark, CancellationToken token)
    {
        static Dictionary<string, string> List(LocalGameSource source, bool isBenchmark, CancellationToken token)
        {
            var root = Directory.GetParent(source.SqPackPath)!.FullName;
            var dirs = new Stack<string>();
            dirs.Push(root);
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (dirs.TryPop(out var directory))
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 || entry.FullName.Equals(source.SqPackPath, StringComparison.OrdinalIgnoreCase)) continue;
                if (entry.Name.Equals("My Games", StringComparison.OrdinalIgnoreCase) || (!isBenchmark && !GameDirectoryLayout.IsVisible(root, entry))) continue;
                if (entry is DirectoryInfo) dirs.Push(entry.FullName);
                else files[Path.GetRelativePath(root, entry.FullName).Replace('\\', '/')] = entry.FullName;
            }
            return files;
        }
        var old = List(baseline, false, token);
        var current = List(benchmark, true, token);
        var result = new List<BenchmarkAssetDiff>();
        var a = new byte[65536];
        var b = new byte[a.Length];
        foreach (var name in current.Keys.Union(old.Keys, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var change = BenchmarkAssetChange.Modified;
            if (!old.TryGetValue(name, out var before)) change = BenchmarkAssetChange.Added;
            else if (!current.TryGetValue(name, out var after)) change = BenchmarkAssetChange.Removed;
            else
            {
                using var l = File.OpenRead(before);
                using var r = File.OpenRead(after);
                if (l.Length == r.Length && EqualStreams(l, r, l.Length, a, b, token)) continue;
            }
            result.Add(new(name, change, BenchmarkAssetKind.File));
        }
        return result;
    }
}
