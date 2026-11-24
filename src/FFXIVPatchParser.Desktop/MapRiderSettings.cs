using System.IO;
using System.Text.Json;

namespace FFXIVPatchParser.Desktop;

internal static class MapRiderSettings
{
    private static string DirectoryPath => Path.Combine(Workspace.Temp, "ui");

    internal static CharacterAppearancePreset? Appearance => Read<CharacterAppearancePreset>("map-appearance.json");
    internal static string? Mount => Read<string>("map-mount.json");
    internal static event EventHandler? AppearanceChanged;
    internal static void SaveAppearance(CharacterAppearancePreset preset)
    {
        Save("map-appearance.json", preset);
        AppearanceChanged?.Invoke(null, EventArgs.Empty);
    }
    internal static void SaveMount(string model) => Save("map-mount.json", model);

    private static T? Read<T>(string file) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(DirectoryPath, file))); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private static void Save<T>(string file, T value)
    {
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath, file);
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            File.WriteAllText(pending, JsonSerializer.Serialize(value));
            File.Move(pending, path, overwrite: true);
        }
        finally { File.Delete(pending); }
    }
}
