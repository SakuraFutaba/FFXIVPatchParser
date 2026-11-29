using System.Reflection.PortableExecutable;
using System.Text;

namespace FFXIVPatchParser;

public sealed partial class LocalGameSource
{
    /// <summary>读取本地客户端数据段的静态路径字面量，再以当前 SqPack 索引验证。</summary>
    public SqPackPathImportResult ImportExecutablePathReferences(CancellationToken token = default,
        IProgress<string>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        var executable = FindGameExecutable() ?? throw new FileNotFoundException("当前 SqPack 安装目录旁找不到客户端程序。");
        using var stream = File.OpenRead(executable);
        using var pe = new PEReader(stream);
        const int maxBytes = 192 * 1024 * 1024;
        if (stream.Length > maxBytes) throw new InvalidDataException("客户端程序超过扫描上限。");
        if (pe.PEHeaders.PEHeader is null) throw new InvalidDataException("客户端程序缺少 PE 文件头。");
        progress?.Report("正在从客户端数据段提取路径…");

        var candidates = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var section in pe.PEHeaders.SectionHeaders)
        {
            token.ThrowIfCancellationRequested();
            if (!section.SectionCharacteristics.HasFlag(SectionCharacteristics.ContainsInitializedData) ||
                !section.SectionCharacteristics.HasFlag(SectionCharacteristics.MemRead) ||
                section.SectionCharacteristics.HasFlag(SectionCharacteristics.MemExecute)) continue;
            var length = Math.Min(section.SizeOfRawData, Math.Max(0, section.VirtualSize));
            if (length <= 0) continue;
            if (section.PointerToRawData < 0 || (long)section.PointerToRawData + length > stream.Length)
                throw new InvalidDataException("客户端数据段超出文件范围。");
            var bytes = new byte[length];
            stream.Position = section.PointerToRawData;
            stream.ReadExactly(bytes);
            foreach (var path in ExtractFileSystemReferences(bytes).Concat(ExtractWidePathReferences(bytes, token)))
            {
                token.ThrowIfCancellationRequested();
                // 格式化模板需要实际参数才能得到完整路径。
                if (!path.Contains('%') && !path.Contains('{') && !path.Contains('}')) candidates.Add(path);
            }
        }

        var workingDirectory = Path.Combine(Workspace.Temp, "file-paths");
        Directory.CreateDirectory(workingDirectory);
        var file = Path.Combine(workingDirectory, $"executable-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllLines(file, candidates);
            progress?.Report($"已提取 {candidates.Count:N0} 个静态候选，正在核对 SqPack 索引…");
            return ImportFileSystemPaths(file, Path.GetFileName(executable), token, progress);
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }

    private static IEnumerable<string> ExtractWidePathReferences(byte[] bytes, CancellationToken token)
    {
        for (var alignment = 0; alignment < 2; alignment++)
        {
            var start = alignment;
            for (var end = alignment; end + 1 < bytes.Length; end += 2)
            {
                if ((end & 0xFFFE) == 0) token.ThrowIfCancellationRequested();
                if (bytes[end] is >= 32 and <= 126 && bytes[end + 1] == 0) continue;
                if (bytes[end] == 0 && bytes[end + 1] == 0 && end - start is > 10 and <= 2048)
                {
                    // 保留与标准资源相同的路径解析规则。
                    var text = Encoding.Unicode.GetString(bytes, start, end - start);
                    if (text.Contains('/'))
                        foreach (var path in ExtractFileSystemReferences(Encoding.ASCII.GetBytes(text + "\0")))
                            yield return path;
                }
                start = end + 2;
            }
        }
    }
}
