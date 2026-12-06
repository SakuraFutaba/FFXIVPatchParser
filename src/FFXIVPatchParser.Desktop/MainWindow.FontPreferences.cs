using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace FFXIVPatchParser.Desktop;

public partial class MainWindow
{
    private bool fontPreferencesLoaded;

    private void FontPreferencesSettingsLoaded(object sender, RoutedEventArgs e)
    {
        if (fontPreferencesLoaded) return;
        fontPreferencesLoaded = true;
        var settings = FontPreferences.Current;
        UseVsCodeEditorFontSetting.IsChecked = settings.UseEditorSettings;
        UseVsCodeWorkbenchFontSetting.IsChecked = settings.UseEditorForWorkbench;
        VsCodeFontSettingsPath.Text = settings.SettingsPath ?? "";
        ShowFontPreferencesError(FontPreferences.StartupError);
    }

    private void EditorVisualPreferencesSettingsLoaded(object sender, RoutedEventArgs e)
    {
        RainbowIndentSetting.IsChecked = EditorVisualPreferences.RainbowIndentEnabled;
        string? error = EditorVisualPreferences.StartupError;
        ShowEditorVisualPreferencesError(error == null ? null : "无法读取文本编辑器设置。" + error);
    }

    private void ApplyRainbowIndentSetting(object sender, RoutedEventArgs e)
    {
        try
        {
            EditorVisualPreferences.SaveRainbowIndentEnabled(RainbowIndentSetting.IsChecked == true);
            ShowEditorVisualPreferencesError(null);
        }
        catch (Exception ex) when (FontPreferences.IsPreferenceError(ex))
        {
            RainbowIndentSetting.IsChecked = EditorVisualPreferences.RainbowIndentEnabled;
            ShowEditorVisualPreferencesError("无法保存彩虹缩进设置。" + ex.Message);
        }
    }

    private void ShowEditorVisualPreferencesError(string? error)
    {
        EditorVisualPreferencesError.Text = error ?? "";
        EditorVisualPreferencesError.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ChooseVsCodeFontSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 VS Code 字体设置文件",
            Filter = "VS Code 设置文件 (*.json;*.jsonc)|*.json;*.jsonc",
            CheckFileExists = true,
            FileName = "settings.json"
        };
        string? initial = Path.GetDirectoryName(FontPreferences.DefaultSettingsPath());
        if (Directory.Exists(initial)) dialog.InitialDirectory = initial;
        if (dialog.ShowDialog(this) == true) VsCodeFontSettingsPath.Text = dialog.FileName;
    }

    private void ApplyFontSettings(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = VsCodeFontSettingsPath.Text.Trim();
            FontPreferences.Save(new(UseVsCodeEditorFontSetting.IsChecked == true,
                UseVsCodeWorkbenchFontSetting.IsChecked == true,
                path.Length == 0 ? null : Path.GetFullPath(Environment.ExpandEnvironmentVariables(path))));
            ShowFontPreferencesError(null);
            Notify(this, "已应用字体设置。");
        }
        catch (Exception ex) when (FontPreferences.IsPreferenceError(ex))
        {
            ShowFontPreferencesError("无法应用字体。" + ex.Message);
        }
    }

    private void ShowFontPreferencesError(string? error)
    {
        FontPreferencesError.Text = error ?? "";
        FontPreferencesError.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
    }
}
