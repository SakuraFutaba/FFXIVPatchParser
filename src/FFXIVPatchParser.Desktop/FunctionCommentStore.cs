using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FFXIVPatchParser.Desktop;

internal readonly record struct FunctionCommentAnchor(string View, uint Rva, int Line = 0, string? SourceHash = null)
{
    public static FunctionCommentAnchor Assembly(uint rva) => new("assembly", rva);
    public static FunctionCommentAnchor Symbol(uint rva) => new("symbol", rva);
    public static FunctionCommentAnchor CppLocal(uint function, string name) => new("cppLocal", function, SourceHash: name);

    public static FunctionCommentAnchor Cpp(bool reviewed, uint function, int lineIndex, ClientDecompiledLine line)
    {
        // 同一构建也可能更换反编译器配置。连同原文与该行指令一起校验，避免把旧注释挂到其他语句。
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(line.Text));
        hash.AppendData([0]);
        Span<byte> bytes = stackalloc byte[4];
        foreach (var rva in line.Rvas)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, rva);
            hash.AppendData(bytes);
        }
        return new(reviewed ? "reviewedCpp" : "cpp", function, lineIndex + 1, Convert.ToHexString(hash.GetHashAndReset()));
    }
}

internal sealed class FunctionCommentStore
{
    private sealed record SavedNote(FunctionCommentAnchor Anchor, string Text);
    private readonly string path;
    private Dictionary<FunctionCommentAnchor, string> notes;

    public FunctionCommentStore(string directory, string executableSha256)
    {
        if (executableSha256.Length != 64 || !executableSha256.All(char.IsAsciiHexDigit))
            throw new ArgumentException("客户端指纹无效。", nameof(executableSha256));
        Sha256 = executableSha256;
        path = Path.Combine(directory, executableSha256.ToUpperInvariant() + ".json");
        notes = Read();
    }

    public string Sha256 { get; }

    internal static FunctionCommentStore OpenDefault(string executableSha256) =>
        new(Path.Combine(Workspace.Temp, "ui", "function-comments"), executableSha256);

    internal bool Reload()
    {
        var latest = Read();
        if (latest.Count == notes.Count && latest.All(note => notes.GetValueOrDefault(note.Key) == note.Value)) return false;
        notes = latest;
        return true;
    }

    internal Dictionary<string, string> GetCppLocalNames(uint function) => notes
        .Where(note => note.Key.View == "cppLocal" && note.Key.Rva == function && note.Key.Line == 0 && note.Key.SourceHash != null)
        .ToDictionary(note => note.Key.SourceHash!, note => note.Value, StringComparer.Ordinal);

    public string? Get(FunctionCommentAnchor anchor) => notes.GetValueOrDefault(anchor);
    public Dictionary<uint, string> GetSymbols() => notes.Where(note => note.Key.View == "symbol" && note.Key.Line == 0)
        .ToDictionary(note => note.Key.Rva, note => note.Value);

    public Dictionary<uint, string> GetAssemblyComments() => notes.Where(note => note.Key.View == "assembly" && note.Key.Line == 0)
        .ToDictionary(note => note.Key.Rva, note => note.Value);

    public IReadOnlyDictionary<int, string> GetCppLines(bool reviewed, uint function, IReadOnlyList<ClientDecompiledLine> lines)
    {
        var result = new Dictionary<int, string>();
        var view = reviewed ? "reviewedCpp" : "cpp";
        foreach (var (anchor, text) in notes)
        {
            int i = anchor.Line - 1;
            if (anchor.View == view && anchor.Rva == function && (uint)i < (uint)lines.Count &&
                anchor == FunctionCommentAnchor.Cpp(reviewed, function, i, lines[i]))
                result.Add(i, text);
        }
        return result;
    }

    public bool Save(FunctionCommentAnchor anchor, string? original, string text)
    {
        string? value = string.IsNullOrWhiteSpace(text) ? null : text.TrimEnd();
        if (original == value) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // 同一构建的多个窗口可以同时编辑不同的行。锁内合并磁盘最新版本，原子替换整份文件。
        using var mutex = new Mutex(false, @"Local\FFXIVPatchParser.FunctionComments." + Sha256);
        bool acquired;
        try { acquired = mutex.WaitOne(TimeSpan.FromMilliseconds(500)); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) throw new IOException("其他窗口正在保存注释，请重试。");
        try
        {
            notes = Read();
            string? latest = Get(anchor);
            if (latest == value) return true;
            if (latest != original) throw new IOException("此行注释已在其他窗口更改，请重新打开后编辑。");
            if (value != null && anchor.View == "symbol" && notes.Any(note =>
                note.Key.View == "symbol" && note.Key != anchor && note.Value == value))
                throw new IOException("此名称已用于另一个地址。");
            if (value != null && anchor.View == "cppLocal" && notes.Any(note =>
                note.Key.View == "cppLocal" && note.Key.Rva == anchor.Rva && note.Key != anchor && note.Value == value))
                throw new IOException("此名称已用于同一函数中的另一个变量。");
            var next = new Dictionary<FunctionCommentAnchor, string>(notes);
            if (value == null) next.Remove(anchor);
            else next[anchor] = value;
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".partial";
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(output, next.Select(note => new SavedNote(note.Key, note.Value)), Workspace.Json);
                    output.Flush(flushToDisk: true);
                }
                File.Move(temporary, path, overwrite: true);
                notes = next;
            }
            finally { File.Delete(temporary); }
            return true;
        }
        finally { mutex.ReleaseMutex(); }
    }

    private Dictionary<FunctionCommentAnchor, string> Read()
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var entries = JsonSerializer.Deserialize<SavedNote[]>(file, Workspace.Json)
                ?? throw new InvalidDataException("注释文件为空。");
            var result = new Dictionary<FunctionCommentAnchor, string>(entries.Length);
            foreach (var note in entries)
                if (note == null || string.IsNullOrWhiteSpace(note.Text) || !result.TryAdd(note.Anchor, note.Text))
                    throw new InvalidDataException("注释文件含有空白或重复记录。");
            return result;
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }
}
