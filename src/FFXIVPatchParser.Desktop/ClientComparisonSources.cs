using System.IO;

namespace FFXIVPatchParser.Desktop;

internal sealed class ClientComparisonSources(LocalGameSource? beforeGame, LocalGameSource? afterGame) : IDisposable
{
    internal const string BaselineBuild = "2026.11.25.0000.0000";
    internal LocalGameSource? BeforeGame { get; } = beforeGame;
    internal LocalGameSource? AfterGame { get; } = afterGame;
    internal LocalGameSource? CardGame { get; } = beforeGame?.GameVersion == BaselineBuild ? beforeGame : null;

    internal static string? FindExecutable(string folder)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (string.Equals(Path.GetFileName(path), "sqpack", StringComparison.OrdinalIgnoreCase))
            path = Path.GetDirectoryName(path)!;
        return new[]
        {
            Path.Combine(path, "ffxiv_dx11.exe"),
            Path.Combine(path, "game", "ffxiv_dx11.exe"),
            Path.Combine(path, "ffxiv-evercold-bench", "game", "ffxiv_dx11.exe")
        }.FirstOrDefault(File.Exists);
    }

    internal static ClientComparisonSources Open(string beforeExe, string afterExe, CancellationToken token,
        string? beforeSqPack = null, string? afterSqPack = null)
    {
        LocalGameSource? before = null, after = null;
        try
        {
            token.ThrowIfCancellationRequested();
            before = OpenGame(beforeExe, beforeSqPack);
            token.ThrowIfCancellationRequested();
            after = OpenGame(afterExe, afterSqPack);
            token.ThrowIfCancellationRequested();
            return new(before, after);
        }
        catch
        {
            before?.Dispose();
            after?.Dispose();
            throw;
        }
    }

    private static LocalGameSource? OpenGame(string exe, string? folder)
    {
        if (!string.IsNullOrEmpty(folder)) return new LocalGameSource(folder);
        string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(exe))!, "sqpack");
        return Directory.Exists(Path.Combine(path, "ffxiv")) ? new LocalGameSource(path) : null;
    }

    public void Dispose()
    {
        BeforeGame?.Dispose();
        AfterGame?.Dispose();
    }
}
