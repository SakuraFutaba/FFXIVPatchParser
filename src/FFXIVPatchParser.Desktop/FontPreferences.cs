using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Rendering;

namespace FFXIVPatchParser.Desktop;

public static partial class FontPreferences
{
    internal sealed record Preferences(bool UseEditorSettings = true, bool UseEditorForWorkbench = false, string? SettingsPath = null);

    internal sealed record EditorFont(string Family, double Size, FontWeight Weight, FontFeatures Features, double LineHeight = 0)
    {
        internal double ResolvedLineHeight => Math.Max(8, Math.Round(
            LineHeight == 0 ? Size * 1.35 : LineHeight < 8 ? Size * LineHeight : LineHeight,
            MidpointRounding.AwayFromZero));
    }

    private const string DefaultWorkbenchFamily = "Segoe WPC, Segoe UI, Microsoft YaHei, Global User Interface";
    private const string DefaultEditorFamily = "Consolas, Microsoft YaHei, Global User Interface";
    private const string VsCodeEditorFamily = "Consolas, Courier New, Microsoft YaHei, Global User Interface";
    private static string PreferencePath => Path.Combine(Workspace.Temp, "ui", "font-preferences.json");
    private static readonly EditorFont AppEditorFont = new(DefaultEditorFamily, 13d, FontWeights.Normal, new(false));
    private static readonly EditorFont DefaultVsCodeEditor = new(VsCodeEditorFamily, 14d, FontWeights.Normal, new(false));
    private static readonly FontFeatures WorkbenchFeatures = new(true);
    private static readonly DependencyProperty[] StylisticSets = Enumerable.Range(1, 20).Select(i =>
        (DependencyProperty)typeof(Typography).GetField($"StylisticSet{i}Property")!.GetValue(null)!).ToArray();
    private static readonly DependencyProperty AppliedFeaturesProperty = DependencyProperty.RegisterAttached(
        "AppliedFeatures", typeof(FontFeatures), typeof(FontPreferences), new PropertyMetadata(null, ApplyWpfFeatures));
    private static readonly DependencyProperty EditorFeaturesProperty = DependencyProperty.RegisterAttached(
        "EditorFeatures", typeof(FontFeatures), typeof(FontPreferences), new PropertyMetadata(null, OnEditorFeaturesChanged));
    internal static readonly DependencyProperty EditorLineHeightProperty = DependencyProperty.RegisterAttached(
        "EditorLineHeight", typeof(double), typeof(FontPreferences), new PropertyMetadata(AppEditorFont.ResolvedLineHeight, OnEditorFeaturesChanged));

    public static readonly DependencyProperty UseDisassemblyTypographyProperty = RegisterTypography("UseDisassemblyTypography", "DisassemblyFeatures");
    public static readonly DependencyProperty UseWorkbenchTypographyProperty = RegisterTypography("UseWorkbenchTypography", "WorkbenchFeatures");

    internal static Preferences Current { get; private set; } = new();
    internal static string? StartupError { get; private set; }

    public static bool GetUseDisassemblyTypography(DependencyObject target) => (bool)target.GetValue(UseDisassemblyTypographyProperty);
    public static void SetUseDisassemblyTypography(DependencyObject target, bool value) => target.SetValue(UseDisassemblyTypographyProperty, value);
    public static bool GetUseWorkbenchTypography(DependencyObject target) => (bool)target.GetValue(UseWorkbenchTypographyProperty);
    public static void SetUseWorkbenchTypography(DependencyObject target, bool value) => target.SetValue(UseWorkbenchTypographyProperty, value);

    private static DependencyProperty RegisterTypography(string property, string resource) =>
        DependencyProperty.RegisterAttached(property, typeof(bool), typeof(FontPreferences),
            new PropertyMetadata(false, (sender, args) =>
            {
                if (sender is not FrameworkElement element) return;
                if (args.NewValue is true) element.SetResourceReference(AppliedFeaturesProperty, resource);
                else element.ClearValue(AppliedFeaturesProperty);
            }));

    internal static void Initialize(ResourceDictionary resources)
    {
        try
        {
            if (File.Exists(PreferencePath))
                Current = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(PreferencePath), Workspace.Json) ?? new();
            Apply(resources, Current, ResolveEditor(Current));
        }
        catch (Exception ex) when (IsPreferenceError(ex))
        {
            StartupError = ex.Message;
            Apply(resources, Current, DefaultVsCodeEditor);
        }
    }

    internal static void Save(Preferences preferences)
    {
        var editor = ResolveEditor(preferences);
        Directory.CreateDirectory(Path.GetDirectoryName(PreferencePath)!);
        string temporary = PreferencePath + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(preferences, Workspace.Json));
            File.Move(temporary, PreferencePath, overwrite: true);
        }
        finally { File.Delete(temporary); }
        Current = preferences;
        StartupError = null;
        if (Application.Current is { } application) Apply(application.Resources, preferences, editor);
    }

    internal static string DefaultSettingsPath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var stable = Path.Combine(appData, "Code", "User", "settings.json");
        var insiders = Path.Combine(appData, "Code - Insiders", "User", "settings.json");
        return !File.Exists(stable) && File.Exists(insiders) ? insiders : stable;
    }

    internal static bool IsPreferenceError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException;

    private static EditorFont ResolveEditor(Preferences preference)
    {
        if (!preference.UseEditorSettings && !preference.UseEditorForWorkbench) return DefaultVsCodeEditor;
        string path = preference.SettingsPath ?? DefaultSettingsPath();
        if (preference.SettingsPath == null && !File.Exists(path)) return DefaultVsCodeEditor;
        return ReadEditor(File.ReadAllText(path));
    }

    internal static EditorFont ReadEditor(string json)
    {
        using var document = JsonDocument.Parse(json, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("VS Code 设置的顶层应为对象。");
        var family = Read("editor.fontFamily");
        var size = Read("editor.fontSize");
        var weight = Read("editor.fontWeight");
        var lineHeight = Read("editor.lineHeight");
        return new(
            family.ValueKind == JsonValueKind.String ? ParseFamily(family.GetString()!) : VsCodeEditorFamily,
            size.ValueKind == JsonValueKind.Number && size.TryGetDouble(out var px) && double.IsFinite(px) && px > 0
                ? Math.Clamp(px, 6, 100) : DefaultVsCodeEditor.Size,
            ParseWeight(weight),
            FontFeatures.Parse(Read("editor.fontLigatures")),
            lineHeight.ValueKind == JsonValueKind.Number && lineHeight.TryGetDouble(out var height) && double.IsFinite(height)
                ? Math.Clamp(height, 0, 150) : 0);

        JsonElement Read(string name)
        {
            if (root.TryGetProperty("[cpp]", out var cpp) && cpp.ValueKind == JsonValueKind.Object && cpp.TryGetProperty(name, out var setting))
                return setting;
            return root.TryGetProperty(name, out setting) ? setting : default;
        }
    }

    private static string ParseFamily(string cssNames)
    {
        var fonts = cssNames.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(name => name.Trim('\'', '"').Trim())
            .Where(name => name.Length > 0 && name.IndexOfAny(['#', ':', '/', '\\']) < 0)
            .Select(name => name.ToLowerInvariant() switch
            {
                "monospace" or "ui-monospace" => "Consolas",
                "sans-serif" or "system-ui" or "ui-sans-serif" => "Segoe UI",
                "serif" or "ui-serif" => "Times New Roman",
                _ => name
            });
        return string.Join(", ", fonts.Concat(VsCodeEditorFamily.Split(", ")).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private static FontWeight ParseWeight(JsonElement value)
    {
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (text == "bold") return FontWeights.Bold;
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int weight) ||
            (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out weight)))
            return FontWeight.FromOpenTypeWeight(Math.Clamp(weight, 100, 900));
        return FontWeights.Normal;
    }

    private static void Apply(ResourceDictionary resources, Preferences preference, EditorFont vsCode)
    {
        EditorFont code = preference.UseEditorSettings ? vsCode : AppEditorFont;
        resources["WorkbenchFont"] = new FontFamily(preference.UseEditorForWorkbench ? vsCode.Family : DefaultWorkbenchFamily);
        resources["WorkbenchFeatures"] = preference.UseEditorForWorkbench ? vsCode.Features : WorkbenchFeatures;
        resources["DisassemblyFont"] = new FontFamily(code.Family);
        resources["DisassemblyFeatures"] = code.Features;
        resources["DisassemblyFontSize"] = code.Size;
        resources["CppEditorLineHeight"] = code.ResolvedLineHeight;
        double tableFontSize = code.Size - 1;
        resources["DisassemblyTableFontSize"] = tableFontSize;
        resources["DisassemblyRowHeight"] = Math.Max(22, Math.Ceiling(tableFontSize * 1.45));
        resources["DisassemblyFontWeight"] = code.Weight;
    }

    internal static void ApplyCppEditor(TextEditor editor)
    {
        editor.FontFamily = new FontFamily(DefaultEditorFamily);
        editor.FontSize = 13;
        editor.SetResourceReference(Control.FontFamilyProperty, "DisassemblyFont");
        editor.SetResourceReference(Control.FontSizeProperty, "DisassemblyFontSize");
        editor.SetResourceReference(Control.FontWeightProperty, "DisassemblyFontWeight");
        editor.SetResourceReference(EditorFeaturesProperty, "DisassemblyFeatures");
        editor.SetResourceReference(EditorLineHeightProperty, "CppEditorLineHeight");
        editor.TextArea.TextView.ElementGenerators.Add(new CodeLineSpacing(editor));
        editor.TextArea.TextView.LineTransformers.Add(new EditorTypography(editor));
    }

    private static void OnEditorFeaturesChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is TextEditor editor) editor.TextArea.TextView.Redraw();
    }

    private sealed class EditorTypography(TextEditor editor) : IVisualLineTransformer
    {
        public void Transform(ITextRunConstructionContext context, IList<VisualLineElement> elements)
        {
            var features = (FontFeatures?)editor.GetValue(EditorFeaturesProperty) ?? AppEditorFont.Features;
            foreach (var element in elements) element.TextRunProperties.SetTypographyProperties(features);
        }
    }

    private static void ApplyWpfFeatures(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        var features = args.NewValue as FontFeatures;
        Apply(Typography.StandardLigaturesProperty, features?.StandardLigatures);
        Apply(Typography.ContextualLigaturesProperty, features?.ContextualLigatures);
        Apply(Typography.DiscretionaryLigaturesProperty, features?.DiscretionaryLigatures);
        Apply(Typography.HistoricalLigaturesProperty, features?.HistoricalLigatures);
        Apply(Typography.ContextualAlternatesProperty, features?.ContextualAlternates);
        Apply(Typography.KerningProperty, features?.Kerning);
        Apply(Typography.SlashedZeroProperty, features?.SlashedZero);
        for (int i = 0; i < StylisticSets.Length; i++)
            Apply(StylisticSets[i], features?.IsEnabled($"ss{i + 1:00}"));

        void Apply(DependencyProperty property, bool? value)
        {
            if (value is bool on) target.SetValue(property, on);
            else target.ClearValue(property);
        }
    }

    [GeneratedRegex("""(?:'(?<tag>[a-z0-9]{4})'|"(?<tag>[a-z0-9]{4})")\s*(?<state>on|off|[0-9]+)?""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpenTypeFeatures();

    internal sealed class FontFeatures(bool ligatures, IReadOnlyDictionary<string, bool>? custom = null) : TextRunTypographyProperties
    {
        internal static FontFeatures Parse(JsonElement option)
        {
            if (option.ValueKind != JsonValueKind.String) return new(option.ValueKind == JsonValueKind.True);
            var values = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (Match match in OpenTypeFeatures().Matches(option.GetString()!))
            {
                var state = match.Groups["state"].Value;
                values[match.Groups["tag"].Value] = state != "0" && !state.Equals("off", StringComparison.OrdinalIgnoreCase);
            }
            // CSS feature strings leave unspecified ligature tags at the browser's typography defaults.
            return values.Count == 0 ? new(false) : new(true, values);
        }

        internal bool IsEnabled(string tag, bool fallback = false) =>
            custom?.TryGetValue(tag, out bool enabled) == true ? enabled : fallback;
        public override bool StandardLigatures => IsEnabled("liga", ligatures);
        public override bool ContextualLigatures => IsEnabled("clig", ligatures);
        public override bool DiscretionaryLigatures => IsEnabled("dlig");
        public override bool HistoricalLigatures => IsEnabled("hlig");
        public override bool ContextualAlternates => IsEnabled("calt", ligatures);
        public override bool HistoricalForms => false;
        public override bool Kerning => IsEnabled("kern", true);
        public override bool CapitalSpacing => false;
        public override bool CaseSensitiveForms => false;
        public override bool StylisticSet1 => IsEnabled("ss01");
        public override bool StylisticSet2 => IsEnabled("ss02");
        public override bool StylisticSet3 => IsEnabled("ss03");
        public override bool StylisticSet4 => IsEnabled("ss04");
        public override bool StylisticSet5 => IsEnabled("ss05");
        public override bool StylisticSet6 => IsEnabled("ss06");
        public override bool StylisticSet7 => IsEnabled("ss07");
        public override bool StylisticSet8 => IsEnabled("ss08");
        public override bool StylisticSet9 => IsEnabled("ss09");
        public override bool StylisticSet10 => IsEnabled("ss10");
        public override bool StylisticSet11 => IsEnabled("ss11");
        public override bool StylisticSet12 => IsEnabled("ss12");
        public override bool StylisticSet13 => IsEnabled("ss13");
        public override bool StylisticSet14 => IsEnabled("ss14");
        public override bool StylisticSet15 => IsEnabled("ss15");
        public override bool StylisticSet16 => IsEnabled("ss16");
        public override bool StylisticSet17 => IsEnabled("ss17");
        public override bool StylisticSet18 => IsEnabled("ss18");
        public override bool StylisticSet19 => IsEnabled("ss19");
        public override bool StylisticSet20 => IsEnabled("ss20");
        public override bool SlashedZero => IsEnabled("zero");
        public override bool MathematicalGreek => false;
        public override bool EastAsianExpertForms => false;
        public override FontVariants Variants => FontVariants.Normal;
        public override FontCapitals Capitals => FontCapitals.Normal;
        public override FontFraction Fraction => FontFraction.Normal;
        public override FontNumeralStyle NumeralStyle => FontNumeralStyle.Normal;
        public override FontNumeralAlignment NumeralAlignment => FontNumeralAlignment.Normal;
        public override FontEastAsianWidths EastAsianWidths => FontEastAsianWidths.Normal;
        public override FontEastAsianLanguage EastAsianLanguage => FontEastAsianLanguage.Normal;
        public override int StandardSwashes => 0;
        public override int ContextualSwashes => 0;
        public override int StylisticAlternates => 0;
        public override int AnnotationAlternates => 0;
    }
}
