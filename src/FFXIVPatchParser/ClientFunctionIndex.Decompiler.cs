using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace FFXIVPatchParser;

public sealed record ClientDecompiledLine(string Text, IReadOnlyList<uint> Rvas)
{
    public string? AddressText { get; init; }
    // 用于补充汇编的基本块入口，和该行能够直接定位的指令分开保存。
    public IReadOnlyList<uint> BlockStarts { get; init; } = [];
}

public sealed record ClientDecompileBatchResult(
    IReadOnlyDictionary<uint, IReadOnlyList<ClientDecompiledLine>> Functions, IReadOnlyDictionary<uint, string> Failures);

public sealed partial class ClientFunctionIndex
{
    private (string Text, string Hash)? decompilerSymbols;

    private (string Text, string Hash) GetDecompilerSymbols()
    {
        lock (signatureNames)
        {
            if (decompilerSymbols is { } cached) return cached;
            var manifest = new System.Text.StringBuilder();
            foreach (uint rva in signatureNames.Keys.Concat(Functions.Select(f => f.Rva)).Concat(excelGetters.Keys).Distinct().Order())
            {
                string? name = FindVerifiedSymbolName(rva);
                if (name == null || name.Any(char.IsControl)) continue;
                manifest.Append(rva.ToString("X8")).Append('\t').Append(IsExecutableRva(rva) ? 'F' : 'D')
                    .Append('\t').Append(name).Append('\n');
            }
            string text = manifest.ToString();
            var value = (text, Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16]);
            decompilerSymbols = value;
            return value;
        }
    }

    public Task<IReadOnlyList<ClientDecompiledLine>> DecompileAsync(uint rva, CancellationToken token = default) =>
        DecompileAsync(rva, null, token);

    public async Task<IReadOnlyList<ClientDecompiledLine>> DecompileAsync(uint rva, LocalGameSource? game, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        uint start = FindFunction(rva)?.Rva ?? rva;
        if (ReadPrecomputedDecompilation(start) is { Length: > 0 } cached) return cached;
        var result = await DecompileBatchAsync([start], game, token).ConfigureAwait(false);
        return result.Functions.TryGetValue(start, out var lines) ? lines :
            throw new InvalidDataException(result.Failures.GetValueOrDefault(start) ?? $"未生成 0x{start:X} 的伪代码。");
    }

    private sealed record DecompileRequest(uint Rva, CodeRange[] Ranges, bool Bounded, uint[] Targets);

    public async Task<ClientDecompileBatchResult> DecompileBatchAsync(IEnumerable<uint> addresses,
        LocalGameSource? game = null, CancellationToken token = default, bool includeNativeTypes = true)
    {
        var failures = new Dictionary<uint, string>();
        var completed = new Dictionary<uint, IReadOnlyList<ClientDecompiledLine>>();
        var requests = new List<DecompileRequest>();
        var references = new HashSet<uint>();
        foreach (uint rva in addresses.Distinct().Order())
        {
            token.ThrowIfCancellationRequested();
            if (!Map(rva, true, out _, out int available))
            {
                failures[rva] = "地址不在可执行节内。";
                continue;
            }
            var entry = FindFunction(rva);
            if (entry?.Rva != rva) entry = null;
            var ranges = entry == null ? [new CodeRange(rva, ManualRangeEnd(rva, available))] : FunctionRanges(entry);
            var targets = new HashSet<uint>();
            foreach (var row in DisassembleManual(rva, token).Instructions)
            {
                if (row.TargetRva is uint target) targets.Add(target);
                if (row.Encoding.IsIPRelativeMemoryOperand && row.Encoding.IPRelativeMemoryAddress <= uint.MaxValue)
                    targets.Add((uint)row.Encoding.IPRelativeMemoryAddress);
            }
            references.Add(rva);
            references.UnionWith(targets);
            requests.Add(new(rva, ranges, entry != null, targets.Order().ToArray()));
        }
        if (requests.Count == 0) return new(completed, failures);

        string tools = Path.Combine(Workspace.Temp, "decompiler-tools");
        string utility = FindTool(tools, "ghidra_*", "GHIDRA_INSTALL_DIR", "Ghidra/Framework/Utility/lib/Utility.jar",
            "请运行 scripts/Install-ClientDecompiler.ps1 安装本地反编译器，或将 GHIDRA_INSTALL_DIR 指向已有的 Ghidra 解压目录。");
        string ghidra = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(utility)!, "../../../.."));
        string properties = Path.Combine(ghidra, "Ghidra", "application.properties");
        string[] settings = await File.ReadAllLinesAsync(properties, token).ConfigureAwait(false);
        if (!int.TryParse(Property(settings, "application.java.min"), out int javaMin))
            throw new InvalidDataException("Ghidra 的 application.properties 缺少最低 JDK 版本。");
        string java = FindTool(tools, "jdk-*", "JAVA_HOME", OperatingSystem.IsWindows() ? "bin/java.exe" : "bin/java",
            $"此 Ghidra 需要 JDK {javaMin} 或更高版本。请安装并设置 JAVA_HOME。", root => JavaMajorVersion(root) >= javaMin);
        string script = Path.Combine(AppContext.BaseDirectory, "Decompiler", "ExportFunction.java");
        string version = Hash(await File.ReadAllBytesAsync(properties, token).ConfigureAwait(false));
        string scriptId = Hash(await File.ReadAllBytesAsync(script, token).ConfigureAwait(false));
        string cache = Path.Combine(Workspace.Temp, "client-decompiler", Sha256, version);
        Directory.CreateDirectory(cache);
        var symbols = GetDecompilerSymbols();
        var context = BuildDecompilerContext(game != null && MatchesGameSource(game) ? game : null, references, includeNativeTypes, token);
        string typeId = Hash(context.Manifest);
        string Output(uint start) => Path.Combine(cache, $"{scriptId}-{symbols.Hash}-{typeId}-{start:X8}.json");
        using var lease = await OpenLeaseAsync(Path.Combine(cache, "project.lock"), token).ConfigureAwait(false);
        foreach (var request in requests)
            if (File.Exists(Output(request.Rva)))
                completed[request.Rva] = await ReadLinesAsync(Output(request.Rva), token).ConfigureAwait(false);
        var pending = requests.Where(request => !completed.ContainsKey(request.Rva)).ToArray();
        if (pending.Length == 0) return new(completed, failures);

        string project = Path.Combine(cache, "project");
        string scratch = Directory.CreateDirectory(Path.Combine(cache, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string names = Path.Combine(scratch, "symbols.tsv");
            var naming = new System.Text.StringBuilder(symbols.Text);
            foreach (var (rva, name) in context.GetterNames)
                if (FindVerifiedSymbolName(rva) == null) naming.Append($"{rva:X8}\tF\t{name}\n");
            await File.WriteAllTextAsync(names, naming.ToString(), token).ConfigureAwait(false);
            string typesPath = Path.Combine(scratch, "types.json");
            await File.WriteAllBytesAsync(typesPath, context.Manifest, token).ConfigureAwait(false);
            string batch = Path.Combine(scratch, "batch.json");
            string outputs = Directory.CreateDirectory(Path.Combine(scratch, "outputs")).FullName;
            string launch = await RunJavaAsync(java,
                ["-cp", Path.Combine(ghidra, "support", "LaunchSupport.jar"), "LaunchSupport", ghidra, "-vmargs"], token).ConfigureAwait(false);
            string[] vmArgs = launch.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Task<string> RunHeadless(string directory, params string[] options) => RunJavaAsync(java,
                [..vmArgs, "-Djava.awt.headless=true", "-XX:ActiveProcessorCount=2", "-Xmx2g", "-cp", utility, "ghidra.Ghidra",
                 "ghidra.app.util.headless.AnalyzeHeadless", directory, "Client", "-max-cpu", "2", "-noanalysis", ..options],
                token, includeDiagnostics: true);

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

            // 保留每组已完成的结果，个别函数失败不会重跑整批。
            foreach (var group in pending.Chunk(64))
            {
                await File.WriteAllBytesAsync(batch, JsonSerializer.SerializeToUtf8Bytes(group), token).ConfigureAwait(false);
                string log;
                try
                {
                    log = await RunHeadless(project, "-process", "client.exe", "-readOnly", "-scriptPath", Path.GetDirectoryName(script)!,
                        "-postScript", Path.GetFileName(script), "batch", batch, "bounded", outputs, names, "unused", typesPath).ConfigureAwait(false);
                }
                catch (Exception error) when (error is InvalidDataException or InvalidOperationException) { log = error.Message; }
                foreach (var request in group)
                {
                    uint rva = request.Rva;
                    string partial = Path.Combine(outputs, $"{rva:X8}.json");
                    if (!File.Exists(partial)) { failures[rva] = $"Ghidra 未生成 0x{rva:X}。{Tail(log)}"; continue; }
                    try
                    {
                        var lines = await ReadLinesAsync(partial, token).ConfigureAwait(false);
                        if (lines.Length == 0) { failures[rva] = "反编译结果为空。"; continue; }
                        File.Move(partial, Output(rva), true);
                        completed[rva] = lines;
                    }
                    catch (Exception error) when (error is InvalidDataException or JsonException)
                    {
                        failures[rva] = error.Message;
                    }
                }
            }
            return new(completed, failures);
        }
        finally { Directory.Delete(scratch, recursive: true); }

        static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes))[..16];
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
        var retained = lines.Where(line => !hidden.Contains(line)).ToArray();
        int leading = Array.FindIndex(retained, line => !string.IsNullOrWhiteSpace(line.Text));
        if (leading < 0) return [];
        if (hidden.Count == 0 && leading == 0) return lines;
        hidden.AddRange(retained.Take(leading));
        var visible = retained[leading..];
        int signature = declaration < lines.Length ? Array.IndexOf(visible, lines[declaration]) : 0;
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
