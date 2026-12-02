using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace FFXIVPatchParser;

public sealed record ClientDecompiledLine(string Text, IReadOnlyList<uint> Rvas)
{
    // 用于补充汇编的基本块入口，和该行能够直接定位的指令分开保存。
    public IReadOnlyList<uint> BlockStarts { get; init; } = [];
}

public sealed partial class ClientFunctionIndex
{
    public async Task<IReadOnlyList<ClientDecompiledLine>> DecompileAsync(uint rva, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!Map(rva, true, out _, out int available))
            throw new ArgumentOutOfRangeException(nameof(rva), "该 RVA 不在可执行节内。");
        var entry = FindFunction(rva);
        uint start = entry?.Rva ?? rva;
        CodeRange[] ranges = entry != null ? FunctionRanges(entry) : [new(rva, ManualRangeEnd(rva, available))];
        string tools = Path.Combine(Workspace.Temp, "decompiler-tools");
        string utility = FindTool(tools, "ghidra_*", "GHIDRA_INSTALL_DIR", "Ghidra/Framework/Utility/lib/Utility.jar",
            "请运行 scripts/Install-ClientDecompiler.ps1 安装本地反编译器，或将 GHIDRA_INSTALL_DIR 指向已有的 Ghidra 解压目录。");
        string ghidra = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(utility)!, "../../../.."));
        string properties = Path.Combine(ghidra, "Ghidra", "application.properties");
        string[] settings = await File.ReadAllLinesAsync(properties, token).ConfigureAwait(false);
        if (!int.TryParse(Property(settings, "application.java.min"), out int javaMin))
            throw new InvalidDataException("Ghidra 的 application.properties 缺少最低 JDK 版本。");
        string java = FindTool(tools, "jdk-*", "JAVA_HOME", OperatingSystem.IsWindows() ? "bin/java.exe" : "bin/java",
            $"此 Ghidra 需要 JDK {javaMin} 或更高版本。请安装并设置 JAVA_HOME。",
            root => JavaMajorVersion(root) >= javaMin);
        string script = Path.Combine(AppContext.BaseDirectory, "Decompiler", "ExportFunction.java");
        string version = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(properties, token).ConfigureAwait(false)))[..16];
        string scriptId = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(script, token).ConfigureAwait(false)))[..16];
        string cache = Path.Combine(Workspace.Temp, "client-decompiler", Sha256, version);
        Directory.CreateDirectory(cache);
        string output = Path.Combine(cache, $"{scriptId}-{start:X8}.json");
        if (File.Exists(output)) return await ReadLinesAsync(output, token).ConfigureAwait(false);
        using var lease = await OpenLeaseAsync(Path.Combine(cache, "project.lock"), token).ConfigureAwait(false);
        if (File.Exists(output)) return await ReadLinesAsync(output, token).ConfigureAwait(false);

        string project = Path.Combine(cache, "project");
        string scratch = Directory.CreateDirectory(Path.Combine(cache, Guid.NewGuid().ToString("N"))).FullName;
        string partial = Path.Combine(scratch, "lines.json");
        try
        {
            string boundaries = Path.Combine(scratch, "ranges.txt");
            await File.WriteAllLinesAsync(boundaries, ranges.Select(range => $"{range.Start:X} {range.End:X}"), token).ConfigureAwait(false);
            string launch = await RunJavaAsync(java,
                ["-cp", Path.Combine(ghidra, "support", "LaunchSupport.jar"), "LaunchSupport", ghidra, "-vmargs"], token).ConfigureAwait(false);
            string[] vmArgs = launch.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Task<string> RunHeadless(string directory, params string[] options) => RunJavaAsync(java,
                [..vmArgs, "-Djava.awt.headless=true", "-XX:ActiveProcessorCount=2", "-Xmx2g", "-cp", utility, "ghidra.Ghidra",
                 "ghidra.app.util.headless.AnalyzeHeadless", directory, "Client", "-max-cpu", "2", "-noanalysis", ..options],
                token, includeDiagnostics: true);

            // 项目只保留已导入的 PE。每个入口的推断都在独立的只读会话中运行。
            if (!Directory.Exists(project))
            {
                string staging = Directory.CreateDirectory(Path.Combine(scratch, "project")).FullName;
                string copy = Path.Combine(scratch, "client.exe");
                await File.WriteAllBytesAsync(copy, image, token).ConfigureAwait(false);
                string importLog = await RunHeadless(staging, "-import", copy).ConfigureAwait(false);
                if (!File.Exists(Path.Combine(staging, "Client.gpr")))
                    throw new InvalidDataException($"Ghidra 未能导入当前 EXE。{Tail(importLog)}");
                Directory.Move(staging, project);
            }
            string log = await RunHeadless(project, "-process", "client.exe", "-readOnly", "-scriptPath", Path.GetDirectoryName(script)!,
                "-postScript", Path.GetFileName(script), $"{start:X}", boundaries, entry == null ? "inferred" : "bounded", partial).ConfigureAwait(false);
            if (!File.Exists(partial))
                throw new InvalidDataException($"Ghidra 未生成函数 0x{start:X} 的伪代码。{Tail(log)}");
            var lines = await ReadLinesAsync(partial, token).ConfigureAwait(false);
            File.Move(partial, output, true);
            return lines;
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    private static async Task<ClientDecompiledLine[]> ReadLinesAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        var lines = await JsonSerializer.DeserializeAsync<ClientDecompiledLine[]>(stream, cancellationToken: token).ConfigureAwait(false);
        if (lines is not { Length: > 0 } || lines.Any(line => line?.Text == null || line.Rvas == null || line.BlockStarts == null))
            throw new InvalidDataException("Ghidra 输出缺少代码行或指令映射。");
        return WithoutGlobalOverlapWarning(lines);
    }

    private static ClientDecompiledLine[] WithoutGlobalOverlapWarning(ClientDecompiledLine[] lines)
    {
        const string warning = "/* WARNING: Globals starting with '_' overlap smaller symbols at the same address */";
        int declaration = 0;
        bool inComment = false;
        var hidden = new List<ClientDecompiledLine>();
        for (; declaration < lines.Length; declaration++)
        {
            var line = lines[declaration];
            string text = line.Text.Trim();
            if (text.Length == 0) continue;
            if (!inComment && !text.StartsWith("/*", StringComparison.Ordinal)) break;
            if (!inComment && text == warning) hidden.Add(line);
            inComment = !text.EndsWith("*/", StringComparison.Ordinal);
        }
        if (hidden.Count == 0 || declaration == lines.Length) return lines;

        var visible = lines.Take(declaration).Where(line => !hidden.Contains(line))
            .SkipWhile(line => string.IsNullOrWhiteSpace(line.Text) && line.Rvas.Count == 0 && line.BlockStarts.Count == 0)
            .Concat(lines.Skip(declaration)).ToArray();
        int signature = visible.Length - (lines.Length - declaration);
        // Ghidra 有时只把函数入口标在这条注释上。已有的语句映射优先，余下的入口归到声明行。
        var rvas = hidden.SelectMany(line => line.Rvas).Except(visible.SelectMany(line => line.Rvas));
        var blocks = hidden.SelectMany(line => line.BlockStarts).Except(visible.SelectMany(line => line.BlockStarts));
        var target = visible[signature];
        visible[signature] = target with { Rvas = target.Rvas.Concat(rvas).ToArray(), BlockStarts = target.BlockStarts.Concat(blocks).ToArray() };
        return visible;
    }

    private static string? Property(string[] lines, string key) =>
        lines.FirstOrDefault(line => line.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..].Trim('"');

    private static int JavaMajorVersion(string root)
    {
        string path = Path.Combine(root, "release");
        string? version = File.Exists(path) ? Property(File.ReadAllLines(path), "JAVA_VERSION") : null;
        return int.TryParse(version?.Split('.', '-', '+')[0], out int major) ? major : 0;
    }

    private static string FindTool(string tools, string pattern, string variable, string file, string error,
        Func<string, bool>? accepts = null)
    {
        IEnumerable<string> installed = Directory.Exists(tools)
            ? Directory.EnumerateDirectories(tools, pattern).OrderDescending(StringComparer.OrdinalIgnoreCase) : [];
        foreach (var root in installed.Cast<string?>().Append(Environment.GetEnvironmentVariable(variable)))
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            string path = Path.Combine(root, file);
            if (File.Exists(path) && (accepts == null || accepts(root))) return Path.GetFullPath(path);
        }
        throw new FileNotFoundException(error);
    }

    private static async Task<FileStream> OpenLeaseAsync(string path, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 or 11)
            {
                await Task.Delay(150, token).ConfigureAwait(false);
            }
        }
    }

    private static async Task<string> RunJavaAsync(string java, string[] arguments, CancellationToken token, bool includeDiagnostics = false)
    {
        var info = new ProcessStartInfo(java) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("无法启动 Ghidra。");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            throw;
        }
        string output = await stdout.ConfigureAwait(false);
        string error = await stderr.ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Ghidra 进程退出（{process.ExitCode}）。{Tail(output + error)}");
        return includeDiagnostics ? output + error : output;
    }

    private static string Tail(string text) => text.Length <= 1400 ? text.Trim() : text[^1400..].Trim();
}
