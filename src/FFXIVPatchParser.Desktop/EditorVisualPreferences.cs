using System.IO;
using System.Text.Json;

namespace FFXIVPatchParser.Desktop;

internal static class EditorVisualPreferences
{
    private sealed record Preferences(bool RainbowIndentEnabled = true);

    private static string PreferencePath => Path.Combine(Workspace.Temp, "ui", "editor-visual-preferences.json");
    private static Preferences current = new();

    static EditorVisualPreferences()
    {
        try
        {
            if (File.Exists(PreferencePath))
                current = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(PreferencePath), Workspace.Json) ?? new();
        }
        catch (Exception ex) when (FontPreferences.IsPreferenceError(ex))
        {
            StartupError = ex.Message;
        }
    }

    internal static bool RainbowIndentEnabled => current.RainbowIndentEnabled;
    internal static string? StartupError { get; private set; }
    internal static event Action? Changed;

    internal static void SaveRainbowIndentEnabled(bool enabled)
    {
        var preferences = new Preferences(enabled);
        string path = PreferencePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(preferences, Workspace.Json));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }

        bool changed = current != preferences;
        current = preferences;
        StartupError = null;
        if (changed) Changed?.Invoke();
    }
}
