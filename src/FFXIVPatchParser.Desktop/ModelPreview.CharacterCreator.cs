using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace FFXIVPatchParser.Desktop;

public partial class ModelPreview
{
    private GameCreatorOptions? creatorOptions;
    private CancellationTokenSource? creatorRequest, creatorUpdate;
    private readonly Dictionary<int, Slider> creatorSliders = new();
    private readonly Dictionary<int, ComboBox> creatorChoices = new();
    private readonly Dictionary<uint, Task<ImageSource?>> creatorIcons = new();
    private readonly Dictionary<int, CheckBox> creatorFeatureChecks = new();
    private readonly Dictionary<int, Panel> creatorFeatureRows = new();
    private readonly Dictionary<int, CheckBox> paintChecks = new();
    private ComboBox? leftEyePicker, lipMode, lipColor, paintMode, paintColor, featureColor;
    private ComboBox? creatorFacePicker, creatorHairPicker;
    private CheckBox? reversePaint;
    private GameTexture? creatorPaintMask;
    private bool updatingCreator;
    private const int HeightMenu = 201, BustMenu = -1, TailLengthMenu = -2, EarLengthMenu = -3;

    private void ClearCreatorOptions()
    {
        creatorRequest?.Cancel();
        creatorUpdate?.Cancel();
        creatorOptions = null;
        ResetCreatorRows();
        ApplyCreatorHeight();
    }

    private void ResetCreatorRows()
    {
        creatorPaintMask = null;
        leftEyePicker = lipMode = lipColor = paintMode = paintColor = featureColor = null;
        creatorFacePicker = creatorHairPicker = null;
        reversePaint = null;
        creatorFeatureChecks.Clear();
        creatorFeatureRows.Clear();
        paintChecks.Clear();
        creatorSliders.Clear();
        creatorChoices.Clear();
        foreach (var picker in new[] { SkinColors, HairColors, HighlightColors, EyeColors })
            MoveColorRow(picker, BasicColorControls);
        CreatorControls.Children.Clear();
    }

    private static void MoveColorRow(ComboBox picker, Panel destination, string? label = null)
    {
        if (picker.Parent is not DockPanel row || row.Parent is not Panel parent) return;
        if (label != null && row.Children[0] is TextBlock caption) caption.Text = label;
        parent.Children.Remove(row);
        destination.Children.Add(row);
    }

    private async Task LoadCreatorOptionsAsync()
    {
        creatorRequest?.Cancel();
        creatorUpdate?.Cancel();
        if (activePalette is not { } palette || partCode is not { } code || source is not { } game ||
            TribeColors.SelectedItem is not GameCharacterTribe tribe)
        {
            ClearCreatorOptions();
            return;
        }
        using var request = new CancellationTokenSource();
        creatorRequest = request;
        try
        {
            var options = await Task.Run(() => game.ReadCharacterCreatorOptions(code, tribe.Id, request.Token), request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (source != game || partCode != code || !ReferenceEquals(TribeColors.SelectedItem, tribe)) return;
            creatorOptions = options;
            ResetCreatorRows();
            if (options == null) return;
            updatingCreator = true;
            try
            {
                foreach (var menu in options.Menus)
                {
                    var label = menu.LabelId;
                    string Name(string fallback) => menu.LocalizedLabel ?? fallback;
                    switch (label)
                    {
                        case HeightMenu: AddSlider(HeightMenu, Name("身高"), menu.Default); break;
                        case 238: creatorFacePicker = AddPartPicker(Name("脸部"), "fac", tribe.Faces); break;
                        case 202: MoveColorRow(SkinColors, CreatorControls, Name("肤色")); break;
                        case 234: creatorHairPicker = AddPartPicker(Name("发型"), "hir", tribe.Hairstyles); break;
                        case 236:
                            MoveColorRow(HairColors, CreatorControls, Name("发色"));
                            MoveColorRow(HighlightColors, CreatorControls);
                            break;
                        case 222 or 225 or 253 or 256 or 1000 or 1041:
                            AddSlider(TailLengthMenu, Name("尾巴长度"), menu.Default,
                                options.Menus.SelectMany(item => item.Options).FirstOrDefault(choice => choice.Part?.Slot == "til")?.IconId ?? 0);
                            break;
                        case 210 or 213 or 216 or 219 or 1015 or 1034: AddSlider(EarLengthMenu, Name("耳朵大小"), menu.Default); break;
                        case 241: AddChoices(label, Name("脸部轮廓"), menu.Options); break;
                        case 242: AddChoices(label, Name("眉毛"), menu.Options); break;
                        case 243: AddChoices(label, Name("眼睛"), menu.Options); break;
                        case 244: AddChoices(label, Name("眼瞳"), menu.Options); break;
                        case 245:
                            MoveColorRow(EyeColors, CreatorControls, Name("瞳色"));
                            leftEyePicker = AddPalette("左瞳", palette.Eyes, "与右瞳相同");
                            break;
                        case 246: AddChoices(label, Name("鼻型"), menu.Options); break;
                        case 247: AddChoices(label, Name("嘴型"), menu.Options); break;
                        case 248:
                            lipMode = AddTonePicker("唇色浓淡", true);
                            lipColor = AddPalette(Name("唇色"), palette.DarkLips);
                            lipColor.IsEnabled = false;
                            break;
                        case 249: AddPaintControls(Name("面妆"), menu.Options); break;
                        case 250:
                            paintMode = AddTonePicker("面妆浓淡", false);
                            paintColor = AddPalette(Name("面妆颜色"), palette.DarkPaint);
                            break;
                        case 1740 or 1741 or 1742 or 1743 or 1746 or 1747 or 1749 or 1751 or 1755:
                            var row = new WrapPanel();
                            creatorFeatureRows[label] = row;
                            var featureName = label switch
                            {
                                1742 or 1749 or 1755 => "刺青",
                                1743 => Name("耳饰"),
                                1746 => Name("瞳孔轮廓"),
                                _ => Name("黑痣与伤痕等")
                            };
                            AddCreatorRow(CreatorControls, featureName, row);
                            break;
                        case 1046 or 1744 or 1745 or 1748 or 1750 or 1756:
                            featureColor ??= AddPalette(label is 1744 or 1750 or 1756 ? "刺青颜色"
                                : Name(label == 1745 ? "耳饰颜色" : "特征颜色"), palette.Features, "默认");
                            break;
                        default:
                            if (menu.CustomizeField == 23) AddSlider(BustMenu, Name("胸围"), menu.Default);
                            else if (menu.CustomizeField == 22)
                                AddChoices(label, Name(menu.Options.Any(option => option.Part?.Slot == "til") ? "尾巴形状" : "耳朵形状"), menu.Options);
                            break;
                    }
                }
                RebuildCreatorFeatures();
            }
            finally { updatingCreator = false; }
            ApplyCreatorHeight();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (!request.IsCancellationRequested) AppearanceStatus.Text = "外观选项读取失败 · " + ex.Message; }
        finally { if (ReferenceEquals(creatorRequest, request)) creatorRequest = null; }
    }

    private void AddCreatorRow(Panel panel, string label, FrameworkElement control)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var caption = new TextBlock { Text = label, Width = 82, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(caption, Dock.Left);
        AutomationProperties.SetName(control, label);
        row.Children.Add(caption);
        row.Children.Add(control);
        panel.Children.Add(row);
    }

    private void AddSlider(int id, string label, int initial, uint icon = 0)
    {
        var slider = new Slider { Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true,
            Value = Math.Clamp(initial, 0, 100), VerticalAlignment = VerticalAlignment.Center };
        creatorSliders[id] = slider;
        var dock = new DockPanel();
        var number = new TextBlock { Width = 34, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
        number.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Slider.Value)) { Source = slider, StringFormat = "0" });
        DockPanel.SetDock(number, Dock.Right);
        dock.Children.Add(number);
        dock.Children.Add(slider);
        if (icon != 0) dock.Children.Insert(0, CreatorChoiceContent(new(0, "", icon)));
        AddCreatorRow(CreatorControls, label, dock);
        slider.ValueChanged += (_, _) =>
        {
            if (id == HeightMenu) ApplyCreatorHeight();
            else QueueCreatorUpdate();
        };
    }

    private void AddChoices(int id, string label, IReadOnlyList<GameCreatorOption> options)
    {
        if (options.Count == 0) return;
        var picker = new ComboBox();
        foreach (var option in options)
            picker.Items.Add(new ComboBoxItem { Content = CreatorChoiceContent(option), Tag = option });
        picker.SelectedIndex = 0;
        creatorChoices[id] = picker;
        AddCreatorRow(CreatorControls, label, picker);
        picker.SelectionChanged += (_, _) => QueueCreatorUpdate();
    }

    private ComboBox AddPartPicker(string label, string slot, IReadOnlyList<GameCharacterPartOption> options)
    {
        var current = VisiblePart(slot);
        var items = options.ToList();
        if (current != null && !items.Any(part => part.Path == current.Path)) items.Add(current);
        var picker = new ComboBox { MaxDropDownHeight = 280 };
        foreach (var part in items)
            picker.Items.Add(new ComboBoxItem { Content = CreatorChoiceContent(new(0, part.Label, part.IconId)), Tag = part });
        SelectCreatorPart(picker, current);
        AddCreatorRow(CreatorControls, label, picker);
        picker.SelectionChanged += (_, _) =>
        {
            if (updatingCreator || picker.SelectedItem is not ComboBoxItem { Tag: GameCharacterPartOption part }) return;
            desiredParts[slot] = part;
            if (slot == "fac") RebuildCreatorFeatures();
            RefreshSlotButtons();
            UpdatePartChoices();
            QueueCreatorUpdate();
        };
        return picker;
    }

    private void SyncCreatorParts()
    {
        if (creatorFacePicker == null && creatorHairPicker == null) return;
        var previous = updatingCreator;
        updatingCreator = true;
        try
        {
            SelectCreatorPart(creatorFacePicker, VisiblePart("fac"));
            SelectCreatorPart(creatorHairPicker, VisiblePart("hir"));
        }
        finally { updatingCreator = previous; }
    }

    private static void SelectCreatorPart(ComboBox? picker, GameCharacterPartOption? current)
    {
        if (picker == null) return;
        picker.SelectedItem = picker.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
            item.Tag is GameCharacterPartOption part && part.Path == current?.Path);
    }

    private void AddPaintControls(string label, IReadOnlyList<GameCreatorOption> options)
    {
        var stack = new StackPanel();
        var entries = new WrapPanel();
        stack.Children.Add(entries);
        foreach (var choice in options)
        {
            var check = new CheckBox
            {
                Content = CreatorChoiceContent(choice with { Label = choice.Value == 0 ? "无面妆" : "" }),
                ToolTip = choice.Label, Margin = new Thickness(0, 2, 8, 3), IsChecked = choice.Value == 0
            };
            AutomationProperties.SetName(check, choice.Label);
            paintChecks[choice.Value] = check;
            entries.Children.Add(check);
            check.Click += (_, _) =>
            {
                if (choice.Value == 0) SetFacePaint(0);
                else UpdatePaintSelection();
                QueueCreatorUpdate();
            };
        }
        var mirror = new CheckBox { Content = "反转", Margin = new Thickness(0, 4, 0, 0), IsEnabled = false };
        mirror.Click += (_, _) => QueueCreatorUpdate();
        reversePaint = mirror;
        stack.Children.Add(mirror);
        AddCreatorRow(CreatorControls, label, stack);
    }

    private int[] SelectedPaintIds() => paintChecks.Where(entry => entry.Key != 0 && entry.Value.IsChecked == true)
        .Select(entry => entry.Key).ToArray();

    private void UpdatePaintSelection()
    {
        var any = paintChecks.Any(entry => entry.Key != 0 && entry.Value.IsChecked == true);
        if (paintChecks.TryGetValue(0, out var none)) none.IsChecked = !any;
        if (reversePaint != null) reversePaint.IsEnabled = any;
    }

    private void SetFacePaint(int id, bool reversed = false)
    {
        foreach (var (value, check) in paintChecks) check.IsChecked = value == id;
        if (reversePaint != null) reversePaint.IsChecked = reversed;
        UpdatePaintSelection();
    }

    private FrameworkElement CreatorChoiceContent(GameCreatorOption choice)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (choice.IconId != 0)
        {
            var image = new Image { Width = 22, Height = 22, Margin = new Thickness(0, 0, 6, 0) };
            image.Loaded += async (_, _) =>
            {
                if (source is not { } game) return;
                if (!creatorIcons.TryGetValue(choice.IconId, out var icon))
                    creatorIcons[choice.IconId] = icon = Task.Run<ImageSource?>(() =>
                    {
                        try { return game.ReadCreatorIcon(choice.IconId) is { } texture ? CreateBitmap(texture, PixelFormats.Bgra32) : null; }
                        catch (Exception ex) when (ex is System.IO.IOException or InvalidDataException or ObjectDisposedException or NotSupportedException) { return null; }
                    });
                image.Source = await icon;
            };
            row.Children.Add(image);
        }
        row.Children.Add(new TextBlock { Text = choice.Label, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private ComboBox AddPalette(string label, IReadOnlyList<GameCharacterColorChoice> colors, string? empty = null)
    {
        var picker = new ComboBox { MaxDropDownHeight = 280, ItemTemplate = (DataTemplate)PlayerColors.FindResource("PaletteChoice") };
        FillPalette(picker, colors, empty);
        AddCreatorRow(CreatorControls, label, picker);
        picker.SelectionChanged += (_, _) => QueueCreatorUpdate();
        return picker;
    }

    private static void FillPalette(ComboBox picker, IReadOnlyList<GameCharacterColorChoice> colors, string? empty = null)
    {
        var items = colors.Select(CreateColorItem);
        if (empty != null) items = new[] { new CharacterColorItem(empty, Brushes.Transparent, null, empty) }.Concat(items);
        var index = picker.SelectedIndex;
        picker.ItemsSource = items.ToArray();
        picker.SelectedIndex = picker.Items.Count == 0 ? -1 : Math.Clamp(index, 0, picker.Items.Count - 1);
    }

    private ComboBox AddTonePicker(string label, bool supportsNone)
    {
        var picker = new ComboBox { ItemsSource = supportsNone ? new[] { "无", "浓艳", "清淡" } : new[] { "浓艳", "清淡" }, SelectedIndex = 0 };
        AddCreatorRow(CreatorControls, label, picker);
        picker.SelectionChanged += (_, _) =>
        {
            if (activePalette is not { } palette || (supportsNone ? lipColor : paintColor) is not { } colors) return;
            var previous = updatingCreator;
            updatingCreator = true;
            try
            {
                var dark = supportsNone ? picker.SelectedIndex != 2 : picker.SelectedIndex != 1;
                FillPalette(colors, supportsNone ? dark ? palette.DarkLips : palette.LightLips : dark ? palette.DarkPaint : palette.LightPaint);
                if (supportsNone) colors.IsEnabled = picker.SelectedIndex > 0;
            }
            finally { updatingCreator = previous; }
            QueueCreatorUpdate();
        };
        return picker;
    }

    private void RebuildCreatorFeatures()
    {
        var oldMask = CreatorFeatureMask();
        creatorFeatureChecks.Clear();
        foreach (var row in creatorFeatureRows.Values) row.Children.Clear();
        if (creatorOptions is not { } options || TribeColors.SelectedItem is not GameCharacterTribe tribe) return;
        var path = desiredParts.GetValueOrDefault("fac")?.Path ?? scene?.SourceModel.FaceModelPath;
        var face = Math.Max(0, tribe.Faces.ToList().FindIndex(option => option.Path == path));
        if (face >= options.FaceFeatures.Count) return;
        var features = options.FaceFeatures[face];
        if (features.Count == 0) return;
        foreach (var (menu, row) in creatorFeatureRows)
        {
            var special = menu is 1742 or 1743 or 1746 or 1749 or 1755;
            AddFeatures(row, features.Where(choice => (choice.Value > 16) == special));
        }

        void AddFeatures(Panel row, IEnumerable<GameCreatorOption> choices)
        {
            foreach (var choice in choices)
            {
                var check = new CheckBox { Content = CreatorChoiceContent(choice), IsChecked = (oldMask & choice.Value) != 0,
                    Margin = new Thickness(0, 2, 8, 2) };
                check.Click += (_, _) => QueueCreatorUpdate();
                creatorFeatureChecks[choice.Value] = check;
                row.Children.Add(check);
            }
        }
    }

    private int CreatorFeatureMask() => creatorFeatureChecks.Where(item => item.Value.IsChecked == true).Sum(item => item.Key);
    private int CreatorChoice(int id, int fallback = 1) => creatorChoices.GetValueOrDefault(id)?.SelectedItem
        is ComboBoxItem { Tag: GameCreatorOption option } ? option.Value : fallback;
    private int CreatorSlider(int id) => (int)(creatorSliders.GetValueOrDefault(id)?.Value ?? 50);
    private GameFaceShape? SelectedFaceShape() => creatorOptions == null ? null : new(CreatorChoice(241), CreatorChoice(243),
        CreatorChoice(244) == 2, CreatorChoice(242), CreatorChoice(246), CreatorChoice(247),
        EarShapeMenus.Select(id => CreatorChoice(id, 0)).FirstOrDefault(value => value != 0, 1), CreatorFeatureMask());

    private static readonly int[] EarShapeMenus = [211, 214, 217, 220];

    private GameCharacterBoneShape? SelectedBoneShape()
    {
        if (creatorOptions is not { } options) return null;
        return new(creatorSliders.ContainsKey(BustMenu) ? options.Bust(CreatorSlider(BustMenu)) : Vector3.One,
            creatorSliders.ContainsKey(TailLengthMenu) ? options.Appendage(CreatorSlider(TailLengthMenu)) : 1,
            creatorSliders.ContainsKey(EarLengthMenu) ? options.Appendage(CreatorSlider(EarLengthMenu)) : 1);
    }

    private GameCharacterColors ApplyCreatorColors(GameCharacterColors colors) => colors with
    {
        LeftEye = (leftEyePicker?.SelectedItem as CharacterColorItem)?.Value,
        Lip = lipMode?.SelectedIndex > 0 ? (lipColor?.SelectedItem as CharacterColorItem)?.Value : null,
        FacePaintColor = (paintColor?.SelectedItem as CharacterColorItem)?.Value,
        FacePaintOpacity = (paintColor?.SelectedItem as CharacterColorItem)?.Opacity ?? byte.MaxValue,
        FacePaintMask = creatorPaintMask,
        Tattoo = (featureColor?.SelectedItem as CharacterColorItem)?.Value
    };

    private void ApplyCreatorHeight()
    {
        if (ModelVisual == null || ItemEffectVisual == null) return;
        var transform = scene is { } model && creatorOptions is { } options
            ? new ScaleTransform3D(options.Height(CreatorSlider(HeightMenu)), options.Height(CreatorSlider(HeightMenu)),
                options.Height(CreatorSlider(HeightMenu)), 0, -model.Center.Y * model.Scale, 0)
            : Transform3D.Identity;
        ModelVisual.Transform = ItemEffectVisual.Transform = transform;
    }

    private async void QueueCreatorUpdate()
    {
        if (updatingCreator || creatorOptions == null) return;
        creatorUpdate?.Cancel();
        using var delay = new CancellationTokenSource();
        creatorUpdate = delay;
        try
        {
            await Task.Delay(90, delay.Token);
            CopyCreatorPartChoice();
            await UpdateEquippedPreview();
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        finally { if (ReferenceEquals(creatorUpdate, delay)) creatorUpdate = null; }
    }

    private void CopyCreatorPartChoice()
    {
        foreach (var picker in creatorChoices.Values)
            if (picker.SelectedItem is ComboBoxItem { Tag: GameCreatorOption { Part: { } part } })
                desiredParts[part.Slot] = part;
    }

    private void ApplyCreatorPreset(CharacterAppearancePreset preset)
    {
        updatingCreator = true;
        try
        {
            if (preset.Height is { } height) SliderValue(HeightMenu, height);
            SliderValue(BustMenu, preset.Bust);
            SliderValue(TailLengthMenu, preset.AppendageSize);
            SliderValue(EarLengthMenu, preset.AppendageSize);
            foreach (var menu in creatorChoices.Where(choice => choice.Value.Items.OfType<ComboBoxItem>()
                         .Any(item => item.Tag is GameCreatorOption { Part: not null })))
                Pick(menu.Key, preset.AppendageType);
            if (preset.Shape is { } shape)
            {
                Pick(241, shape.Jaw);
                Pick(242, shape.Eyebrows);
                Pick(243, shape.EyeShape);
                Pick(244, shape.SmallIris ? 2 : 1);
                Pick(246, shape.Nose);
                Pick(247, shape.Mouth);
                foreach (var id in EarShapeMenus) Pick(id, shape.EarShape);
                RebuildCreatorFeatures();
                foreach (var (bit, control) in creatorFeatureChecks) control.IsChecked = (shape.FeatureMask & bit) != 0;
            }
            SetFacePaint(preset.FacePaint, preset.FacePaintReversed);
            Set(leftEyePicker, preset.RightEyeColor != preset.EyeColor ? 1 + preset.EyeColor : 0);
            Set(lipMode, preset.Lipstick ? 1 + (preset.LipColor >> 7) : 0);
            Set(lipColor, preset.LipColor & 0x7F);
            Set(paintMode, preset.FacePaintColor >> 7);
            Set(paintColor, preset.FacePaintColor & 0x7F);
            Set(featureColor, 1 + preset.FeatureColor);
            CopyCreatorPartChoice();
        }
        finally { updatingCreator = false; }

        void SliderValue(int id, int value)
        {
            if (creatorSliders.TryGetValue(id, out var slider)) slider.Value = Math.Clamp(value, 0, 100);
        }
        void Pick(int id, int value)
        {
            if (creatorChoices.TryGetValue(id, out var picker) && picker.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Tag is GameCreatorOption option && option.Value == value) is { } choice)
                picker.SelectedItem = choice;
        }
        static void Set(ComboBox? picker, int index)
        {
            if (picker != null && index >= 0 && index < picker.Items.Count) picker.SelectedIndex = index;
        }
    }

    private async void RandomizeCharacter(object sender, RoutedEventArgs e)
    {
        if (TribeColors.SelectedItem is not GameCharacterTribe tribe || creatorOptions == null) return;
        creatorUpdate?.Cancel();
        updatingCreator = changingAppearance = true;
        try
        {
            var random = Random.Shared;
            if (tribe.Faces.Count > 0) desiredParts["fac"] = tribe.Faces[random.Next(tribe.Faces.Count)];
            if (tribe.Hairstyles.Count > 0) desiredParts["hir"] = tribe.Hairstyles[random.Next(tribe.Hairstyles.Count)];
            foreach (var slider in creatorSliders.Values) slider.Value = random.Next(101);
            foreach (var picker in creatorChoices.Values) picker.SelectedIndex = random.Next(picker.Items.Count);
            if (paintChecks.Count > 0) SetFacePaint(paintChecks.Keys.ElementAt(random.Next(paintChecks.Count)));
            foreach (var picker in new[] { SkinColors, HairColors, HighlightColors, EyeColors, leftEyePicker, lipMode, lipColor,
                         paintMode, paintColor, featureColor })
                if (picker?.Items.Count > 0) picker.SelectedIndex = random.Next(picker.Items.Count);
            RebuildCreatorFeatures();
            foreach (var check in creatorFeatureChecks.Values) check.IsChecked = random.Next(2) == 1;
            CopyCreatorPartChoice();
            UpdatePartChoices();
            RefreshSlotButtons();
        }
        finally { updatingCreator = changingAppearance = false; }
        await UpdateEquippedPreview();
    }

    private async void LobbyStageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (source == null || !CharacterMode || LobbyStageChoice.SelectedIndex < 0) return;
        try { await SetLobbyStageAsync(LobbyStageChoice.SelectedIndex == 5 ? 0 : LobbyStageChoice.SelectedIndex + 1); }
        catch (Exception ex) { SetModelStatus("无法读取预览环境 · " + ex.Message, error: true); }
    }
}
