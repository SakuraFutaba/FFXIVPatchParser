using FFXIVPatchParser;
using System.Text.Json;

try
{
    if (args.Length == 0 || args[0] is "--help" or "help")
    {
        Console.WriteLine("FFXIVPatchParser\n  snapshot --game <game-root-or-sqpack> [--output tmp/snapshots/<name>] [--sheets Item,Action]\n  self-test\nExports CHS and language-neutral sheets, including raw column types and SeString bytes.");
        Console.WriteLine("  symbols-transfer <source-exe> <entries.json> <target-exe> [output.json]\n  symbols-repair <catalog.json> <target-exe> [output.json]");
        return 0;
    }
    if (args[0] == "self-test") { SnapshotTests.Run(); return 0; }
    if (args[0] is "symbols-transfer" or "symbols-repair")
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        var token = cancellation.Token;
        bool transfer = args[0] == "symbols-transfer";
        int targetArgument = transfer ? 3 : 2;
        if (args.Length < targetArgument + 1 || args.Length > targetArgument + 2)
            throw new ArgumentException("Invalid symbol catalog arguments. See --help.");
        var target = ClientFunctionIndex.Open(args[targetArgument], token, loadSymbolCatalog: false);
        ClientSymbolCatalog catalog;
        if (transfer)
        {
            using var input = File.OpenRead(args[2]);
            var entries = JsonSerializer.Deserialize<ClientSymbolSource>(input, ClientSymbolCatalog.JsonOptions)
                ?? throw new InvalidDataException("来源符号目录为空。");
            var source = ClientFunctionIndex.Open(args[1], token, loadSymbolCatalog: false);
            catalog = target.TransferSymbols(source, entries, token);
        }
        else catalog = target.RepairSymbols(ClientSymbolCatalog.Read(args[1]), token);
        string destination = args.Length > targetArgument + 1 ? args[targetArgument + 1] :
            Path.Combine(Workspace.Temp, "client-symbols", catalog.Sha256 + ".json");
        catalog.Save(destination);
        Console.WriteLine($"已定位 {catalog.Symbols.Count(symbol => symbol.TargetRva.HasValue):N0} / {catalog.Symbols.Length:N0}，证据地址 {catalog.Locations.Length:N0}");
        Console.WriteLine(Path.GetFullPath(destination));
        return 0;
    }
    if (args[0] != "snapshot") throw new ArgumentException("Unknown command.");
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var i = 1; i < args.Length; i += 2)
    {
        if (i + 1 >= args.Length || args[i] is not ("--game" or "--output" or "--sheets") || !options.TryAdd(args[i], args[i + 1]))
            throw new ArgumentException($"Invalid or duplicate option: {args[i]}");
    }
    var output = options.GetValueOrDefault("--output") ?? $"tmp/snapshots/chs-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}";
    var game = options.GetValueOrDefault("--game") ?? Environment.GetEnvironmentVariable("FFXIV_GAME_PATH");
    if (string.IsNullOrWhiteSpace(game)) throw new ArgumentException("Specify --game or set FFXIV_GAME_PATH.");
    return SnapshotExporter.Run(game, output,
        options.GetValueOrDefault("--sheets")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}
