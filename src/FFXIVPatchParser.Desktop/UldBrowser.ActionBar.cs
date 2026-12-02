using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace FFXIVPatchParser.Desktop;

public partial class UldBrowser
{
    private const string ActionBarPreviewTitle = "快捷栏与职业量谱";
    private ActionBarConfiguration? actionBarConfiguration;
    private string? actionBarImportPath;
    private IReadOnlyList<GameActionBarJob> actionBarJobs = [];
    private readonly Dictionary<(byte Type, uint Id), ActionBarIcon> actionBarIcons = [];
    private bool updatingActionBarChoices;
    private int preferredActionBarJob;
    private int actionBarIconRevision, actionBarImportRevision;
    private bool loadingActionBarIcons;
    private IReadOnlyList<ActionBarRenderedSlot> renderedActionBarSlots = [];
    private readonly List<(int Bar, int Slot, LayoutNode Node)> actionBarKeyLabels = [];
    private sealed record ActionBarRenderedSlot(int BarNumber, ActionBarSlot Command, ActionBarSlotVisual Visual);
    private sealed record ActionBarChoice(int Id, string Name) { public override string ToString() => Name; }
    private sealed record ActionBarIcon(BitmapSource? Bitmap, string Name);

    private bool IsActionBarPreview => Layouts?.SelectedItem is LayoutRow { ActionBarPreview: true };
    private bool UsesActionBarConfiguration => ActionBarMode?.SelectedIndex == 1 && actionBarConfiguration != null;
    private bool ShowsActionBarHud => UsesActionBarConfiguration && ActionBarScope?.SelectedIndex == 1;
    private static bool IsActionBarResource(string? path) => Path.GetFileNameWithoutExtension(path?.Replace('\\', '/')) is { } name &&
        (name.Equals("ActionBar", StringComparison.OrdinalIgnoreCase) || name.Equals("ActionBarCustom", StringComparison.OrdinalIgnoreCase));
    private static int ChoiceId(ComboBox choice, int fallback = 1) => (choice.SelectedItem as ActionBarChoice)?.Id ?? fallback;
    private ActionBarHud? SelectedActionBarHud => UsesActionBarConfiguration ? actionBarConfiguration!.Layouts.FirstOrDefault(hud =>
        hud.LayoutNumber == ChoiceId(ActionBarHudLayout) && hud.BarNumber == ChoiceId(ActionBarNumber)) : null;
    private int SelectedActionBarPage => UsesActionBarConfiguration ? SelectedActionBarHud?.PageNumber ?? ChoiceId(ActionBarNumber) : 1;

    private void ResetActionBarSource()
    {
        actionBarConfiguration = null;
        actionBarImportPath = null;
        actionBarJobs = [];
        actionBarIcons.Clear();
        actionBarText.Clear();
        actionBarKeyLabels.Clear();
        renderedActionBarSlots = [];
        gaugeResources.Clear();
        pendingGauges.Clear();
        danceStepRules = new Dictionary<uint, uint>();
        ResetActionDetails();
        ResetActionBarSimulation();
        StopActionBarCooldown();
        ResetActionBarRuntimeStates();
        preferredActionBarJob = 0;
        actionBarImportRevision++;
        actionBarIconRevision++;
        loadingActionBarIcons = false;
        if (ActionBarMode != null) ActionBarMode.SelectedIndex = 0;
        UpdateActionBarControls();
    }

    private Action CaptureActionBarSettings()
    {
        if (!IsActionBarResource(requestedUld)) return () => { };
        var configuration = actionBarConfiguration;
        var importPath = actionBarImportPath;
        var jobs = actionBarJobs;
        var restoreRuntime = CaptureActionBarRuntimeStates();
        var state = (Mode: ActionBarMode.SelectedIndex, Hud: ChoiceId(ActionBarHudLayout), Bar: ChoiceId(ActionBarNumber),
            Job: preferredActionBarJob, Scope: ActionBarScope.SelectedIndex, Zoom: ActionBarZoom.SelectedIndex,
            Cooldown: ActionBarCooldownEnabled.IsChecked, Time: ActionBarCooldownTime.Value,
            CooldownCommand: (ActionBarCooldownCommand.SelectedItem as CooldownChoice)?.Id);
        return () =>
        {
            if (!ReferenceEquals(actionBarConfiguration, configuration)) actionBarIcons.Clear();
            actionBarConfiguration = configuration;
            actionBarImportPath = importPath;
            actionBarJobs = jobs;
            preferredActionBarJob = state.Job;
            restoreRuntime();
            updatingActionBarChoices = true;
            ActionBarMode.SelectedIndex = state.Mode;
            ActionBarScope.SelectedIndex = state.Scope;
            ActionBarZoom.SelectedIndex = state.Zoom;
            ActionBarCooldownEnabled.IsChecked = state.Cooldown;
            restoredCooldown = (state.CooldownCommand, state.Time);
            updatingActionBarChoices = false;
            UpdateActionBarControls(state.Hud, state.Bar);
        };
    }

    private async void ImportActionBarSettings(object sender, RoutedEventArgs e)
    {
        if (source is not { } game || file == null || !IsActionBarResource(requestedUld)) return;
        var documents = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "FINAL FANTASY XIV - A Realm Reborn");
        var adjacent = Path.Combine(Directory.GetParent(game.SqPackPath)?.FullName ?? "", "My Games", "FINAL FANTASY XIV - A Realm Reborn");
        var dialog = new OpenFolderDialog
        {
            Title = "选择角色设置目录",
            InitialDirectory = actionBarImportPath is { } previous ? Directory.Exists(previous) ? previous : Path.GetDirectoryName(previous)
                : Directory.Exists(adjacent) ? adjacent : documents,
            Multiselect = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        await ImportActionBarFileAsync(dialog.FolderName);
    }

    internal async Task ImportActionBarFileAsync(string path)
    {
        if (source is not { } game || file is not { } currentFile || !IsActionBarResource(loadedUld) || stopped) return;
        ImportActionBarButton.IsEnabled = false;
        Status.Text = "正在读取角色快捷栏设置…";
        var request = ++actionBarImportRevision;
        try
        {
            var token = sourceLifetime.Token;
            var imported = await ReadTracked(() =>
            {
                token.ThrowIfCancellationRequested();
                var configuration = ActionBarConfiguration.Read(path);
                var jobs = game.ListActionBarJobs();
                var danceSteps = game.ReadActionReplacementRules(38)
                    .Where(rule => rule is { Type: 8, Parameter: 1, ReplacementActionId: >= 15999 and <= 16002 })
                    .DistinctBy(rule => rule.ActionId).ToDictionary(rule => rule.ActionId, rule => (uint)rule.ReplacementActionId);
                token.ThrowIfCancellationRequested();
                return (configuration, jobs, danceSteps);
            });
            if (request != actionBarImportRevision || !ReferenceEquals(source, game) || !ReferenceEquals(file, currentFile) || stopped) return;
            // 当前客户端的普通快捷栏使用 Custom 资源；切换后，结构检查器与实际预览仍指向同一份 ULD。
            if (!string.Equals(Path.GetFileNameWithoutExtension(loadedUld), "ActionBarCustom", StringComparison.OrdinalIgnoreCase))
                await OpenUldAsync("ui/uld/ActionBarCustom.uld");
            if (request != actionBarImportRevision || !ReferenceEquals(source, game) || stopped) return;
            if (!string.Equals(Path.GetFileNameWithoutExtension(requestedUld), "ActionBarCustom", StringComparison.OrdinalIgnoreCase)) return;
            if (!string.Equals(Path.GetFileNameWithoutExtension(loadedUld), "ActionBarCustom", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(loadedUld, requestedUld, StringComparison.OrdinalIgnoreCase) || file == null)
            {
                Status.Text = "角色设置已读取，但当前游戏资源无法打开快捷栏布局。";
                return;
            }
            danceStepRules = imported.danceSteps;
            ApplyImportedActionBars(imported.configuration, imported.jobs, path);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (request == actionBarImportRevision) Status.Text = "无法导入角色设置：" + ex.Message; }
        finally
        {
            if (request == actionBarImportRevision) ImportActionBarButton.IsEnabled = source != null && file != null && !stopped && !loadingUld &&
                string.Equals(loadedUld, requestedUld, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void ApplyImportedActionBars(ActionBarConfiguration configuration, IReadOnlyList<GameActionBarJob> jobs, string path)
    {
        actionBarConfiguration = configuration;
        actionBarJobs = jobs;
        actionBarImportPath = path;
        actionBarIcons.Clear();
        ResetActionBarRuntimeStates();
        ResetActionBarSimulation();
        actionBarIconRevision++;
        if (!configuration.Slots.Any(slot => slot.ClassJobId == preferredActionBarJob && slot.Type != 0) || preferredActionBarJob <= 0)
            preferredActionBarJob = configuration.SavedGearsetClassJobId ?? configuration.Slots.Where(slot => slot.ClassJobId != 0 && slot.Type != 0)
                .GroupBy(slot => slot.ClassJobId).OrderByDescending(group => group.Count()).ThenBy(group => group.Key).FirstOrDefault()?.Key ?? 0;
        updatingActionBarChoices = true;
        ActionBarMode.SelectedIndex = 1;
        ActionBarScope.SelectedIndex = configuration.Layouts.Count > 0 ? 1 : 0;
        updatingActionBarChoices = false;
        UpdateActionBarControls(configuration.ActiveHudLayout ?? 1, 1);
        if (Layouts.SelectedItem is LayoutRow { ActionBarPreview: true })
        {
            Render();
            QueueActionBarIcons();
        }
        else Layouts.SelectedItem = Layouts.Items.OfType<LayoutRow>().First(layout => layout.ActionBarPreview);
        Status.Text = $"已导入 {string.Join("、", configuration.SourceFiles)}。职业可在预览中切换。" +
            (configuration.ImportNotes.Count > 0 ? "\n" + string.Join("\n", configuration.ImportNotes) : "");
    }

    private void UpdateActionBarControls(int? hudNumber = null, int? barNumber = null)
    {
        if (ActionBarJob == null || updatingActionBarChoices) return;
        updatingActionBarChoices = true;
        try
        {
            ImportedActionBarMode.IsEnabled = actionBarConfiguration != null;
            if (actionBarConfiguration == null) ActionBarMode.SelectedIndex = 0;
            var hud = hudNumber ?? ChoiceId(ActionBarHudLayout);
            var bar = barNumber ?? ChoiceId(ActionBarNumber);
            var huds = actionBarConfiguration?.Layouts.Select(value => value.LayoutNumber).Distinct().Order().ToArray() ?? [];
            SetChoices(ActionBarHudLayout, huds.Length == 0 ? [new(1, "初始布局")] : huds.Select(id => new ActionBarChoice(id, $"HUD 布局 {id}")).ToArray(), hud);
            ActionBarHudLayout.IsEnabled = UsesActionBarConfiguration && huds.Length > 0;
            SetChoices(ActionBarNumber, Enumerable.Range(1, 10).Select(id => new ActionBarChoice(id, $"快捷栏 {id}")).ToArray(), bar);
            var groups = UsesActionBarConfiguration ? actionBarConfiguration!.Slots.Select(slot => slot.ClassJobId).Distinct().Order().ToArray() : [];
            var jobs = actionBarJobs.ToDictionary(job => job.Id, job => job.Name);
            var unassignedSharing = UsesActionBarConfiguration && Enumerable.Range(1, 10).Any(page => actionBarConfiguration!.IsShared(page) == null);
            var choices = groups.Where(id => id > 0 || unassignedSharing)
                .Select(id => new ActionBarChoice(id, id == 0 ? "共享快捷栏" : jobs.GetValueOrDefault(id, $"职业 {id}"))).ToArray();
            if (choices.Length == 0) choices = [new(-1, UsesActionBarConfiguration ? "未导入职业槽位" : "空快捷栏")];
            SetChoices(ActionBarJob, choices, preferredActionBarJob);
            if (ChoiceId(ActionBarJob, 0) > 0) preferredActionBarJob = ChoiceId(ActionBarJob);
            ActionBarJob.IsEnabled = UsesActionBarConfiguration && choices.Length > 1;
            ActionBarHudLayout.Visibility = ActionBarJob.Visibility = ActionBarScope.Visibility = ActionBarZoom.Visibility = ActionBarKeyStyle.Visibility = ExportActionBarButton.Visibility =
                UsesActionBarConfiguration ? Visibility.Visible : Visibility.Collapsed;
            ActionBarNumber.Visibility = UsesActionBarConfiguration && !ShowsActionBarHud ? Visibility.Visible : Visibility.Collapsed;
            ExportActionBarButton.IsEnabled = ShowsActionBarHud;
        }
        finally { updatingActionBarChoices = false; }
    }

    private static void SetChoices(ComboBox combo, ActionBarChoice[] choices, int id)
    {
        combo.ItemsSource = choices;
        combo.SelectedItem = choices.FirstOrDefault(choice => choice.Id == id) ?? choices[0];
    }

    private void ActionBarSettingsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ActionBarJob == null || updatingActionBarChoices) return;
        int selectedJob = ChoiceId(ActionBarJob, -1);
        if (ReferenceEquals(sender, ActionBarJob) && selectedJob >= 0 && selectedJob != preferredActionBarJob)
        {
            preferredActionBarJob = selectedJob;
            ResetActionBarSimulation();
        }
        UpdateActionBarControls();
        if (!IsActionBarPreview) return;
        Render();
        QueueActionBarIcons();
    }

    private IReadOnlyList<ActionBarSlot> ActionBarSlotsForPage(int page) => UsesActionBarConfiguration
        ? actionBarConfiguration!.Slots.Where(slot => slot.ClassJobId == (actionBarConfiguration.IsShared(page) == true ? 0 : ChoiceId(ActionBarJob, 0)) && slot.BarNumber == page).ToArray() : [];

    private IReadOnlyList<ActionBarHud> CurrentActionBarHuds() => ShowsActionBarHud
        ? actionBarConfiguration!.Layouts.Where(hud => hud.LayoutNumber == ChoiceId(ActionBarHudLayout) && (hud.Visible || ShowHidden.IsChecked == true)).OrderBy(hud => hud.BarNumber).ToArray()
        : SelectedActionBarHud is { } hud ? [hud] : [];

    private IReadOnlyList<ActionBarSlot> CurrentActionBarSlots() => ShowsActionBarHud
        ? CurrentActionBarHuds().SelectMany(hud => ActionBarSlotsForPage(hud.PageNumber)).ToArray() : ActionBarSlotsForPage(SelectedActionBarPage);

    private string DescribeActionBarSlots()
    {
        if (!UsesActionBarConfiguration) return "12 个空槽位";
        if (!actionBarConfiguration!.SourceFiles.Contains("HOTBAR.DAT")) return "未导入快捷栏槽位";
        var slots = CurrentActionBarSlots();
        return slots.Count == 0 ? "没有所选职业与内容页的槽位记录" : $"{(ShowsActionBarHud ? $"{CurrentActionBarHuds().Count} 个已显示快捷栏 · " : "")}{slots.Count(slot => slot.Type != 0)} 个已配置槽位";
    }

    private void BuildActionBarPreview(LayoutRow layout)
    {
        actionBarKeyLabels.Clear();
        if (previewContent == null) return;
        var rendered = new List<ActionBarRenderedSlot>();
        if (ShowsActionBarHud)
        {
            int width = actionBarConfiguration!.ScreenWidth ?? 1920, height = actionBarConfiguration.ScreenHeight ?? 1080;
            previewContent.Width = PreviewCanvas.Width = width;
            previewContent.Height = PreviewCanvas.Height = height;
            previewContent.ClipToBounds = true;
            foreach (var hud in CurrentActionBarHuds())
            {
                var canvas = new Canvas();
                var (x, y) = hud.GetTopLeft(width, height, actionBarConfiguration.GlobalScale ?? 1);
                Canvas.SetLeft(canvas, x);
                Canvas.SetTop(canvas, y);
                previewContent.Children.Add(canvas);
                var start = layoutVisuals.Count;
                AddNodes(canvas, layout.Nodes, new HashSet<uint>(), 0);
                ApplyActionBarPreview(hud, layoutVisuals.Skip(start).ToArray(), rendered);
            }
            ActionBarSettingsInfo.Text = $"{width} × {height} · 游戏缩放 {actionBarConfiguration.GlobalScale ?? 1:P0}";
            ActionBarSettingsInfo.ToolTip = "按角色设置定位。点击画布后可使用已导入的快捷键，或直接点击技能离线演练。";
            AddActionBarGaugeHud(previewContent, width, height);
        }
        else
        {
            AddNodes(previewContent, layout.Nodes, new HashSet<uint>(), 0);
            ApplyActionBarPreview(SelectedActionBarHud, layoutVisuals, rendered);
            var hud = SelectedActionBarHud;
            ActionBarSettingsInfo.Text = hud == null ? "12 × 1" : $"{hud.Columns} × {hud.Rows} · {hud.Scale:P0} · 内容页 {hud.PageNumber}";
            ActionBarSettingsInfo.ToolTip = hud == null ? "默认空槽状态" : $"保存位置：X {hud.X:0.##}% · Y {hud.Y:0.##}%\n单栏预览居中显示。";
        }
        renderedActionBarSlots = rendered;
        if (loadingActionBarIcons) ActionBarSettingsInfo.Text += " · 正在读取图标…";
    }

    private void ApplyActionBarPreview(ActionBarHud? hud, IReadOnlyList<LayoutNode> visuals, List<ActionBarRenderedSlot> rendered)
    {
        if (UsesActionBarConfiguration)
            foreach (var visual in visuals) visual.Canvas.ClearValue(ToolTipProperty);
        var bar = hud?.BarNumber ?? ChoiceId(ActionBarNumber);
        var page = UsesActionBarConfiguration ? hud?.PageNumber ?? bar : 1;
        var slots = InitializeActionBarState(hud, UsesActionBarConfiguration ? actionBarConfiguration!.Locked : null, visuals,
            UsesActionBarConfiguration ? actionBarConfiguration!.AllowBarCycling : null);
        var commands = ActionBarSlotsForPage(page).ToDictionary(slot => slot.SlotNumber);
        var parents = visuals.ToLookup(visual => visual.Canvas.Parent);
        foreach (var slot in slots)
        {
            if (UsesActionBarConfiguration && actionBarConfiguration!.KeyBindings(bar, slot.Number).Count > 0 &&
                parents[slot.Container.Canvas].FirstOrDefault(visual => visual.ComponentId == 1005 && visual.Node.NodeId == 1) is { } component &&
                parents[component.Canvas].FirstOrDefault(visual => visual.ComponentId == 1005 && visual.Node.NodeId == 2) is { } keyLabel)
            {
                actionBarKeyLabels.Add((bar, slot.Number, keyLabel));
                UpdateActionBarKeyLabel(bar, slot.Number, keyLabel);
            }
            if (!commands.TryGetValue(slot.Number, out var command) || command.Type == 0)
            {
                if (UsesActionBarConfiguration && actionBarConfiguration!.ShowEmptySlots(bar) == false && ShowHidden.IsChecked != true)
                    slot.Container.Canvas.Visibility = Visibility.Hidden;
                continue;
            }
            var renderedSlot = new ActionBarRenderedSlot(bar, command, slot);
            rendered.Add(renderedSlot);
            slot.IconOwner.Canvas.Visibility = Visibility.Visible;
            slot.IconImage.IsDynamicImage = true;
            slot.IconImage.HasImage = true;
            actionBarIcons.TryGetValue((command.Type, command.Id), out var icon);
            if (slot.IconImage.Image != null) slot.IconImage.Image.Source = icon?.Bitmap;
            slot.Container.Canvas.ToolTip = $"槽位 {slot.Number} · {icon?.Name ?? $"类型 {command.Type} · ID {command.Id}"}";
            if (command.Type == 7) ShowActionBarMacroIndicator(slot);
            if (command.Type == 15 && slot.Nodes.TryGetValue(9, out var gearsetNumber))
            {
                gearsetNumber.Canvas.Visibility = Visibility.Visible;
                SetGameText(gearsetNumber, (command.Id + 1).ToString(), 0, 12, 0xffffffff, 0xff000000);
            }
            if (icon?.Bitmap == null)
                slot.IconImage.Canvas.Children.Add(new Border
                {
                    Width = slot.IconImage.Node.W, Height = slot.IconImage.Node.H, Background = new SolidColorBrush(Color.FromRgb(37, 45, 57)),
                    Child = new TextBlock { Text = loadingActionBarIcons ? "…" : "?", Foreground = Brushes.LightGray, FontSize = 20,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                });
            AttachActionBarVisualFeedback(renderedSlot);
            AttachActionBarRuntimeState(renderedSlot);
        }
        if (visuals.FirstOrDefault(visual => visual.ComponentId == 0 && visual.Node.NodeId == 1) is { } root)
        {
            if (hud != null)
            {
                double scale = hud.Scale * (actionBarConfiguration?.GlobalScale ?? 1);
                root.SetInitialPose(new(null, null, new Vector(scale, scale), (hud.Opacity == 0 ? 255 : hud.Opacity) / 255d, null));
                if (hud.Width > 0 && hud.Height > 0) { root.Canvas.Width = hud.Width; root.Canvas.Height = hud.Height; }
                if (!hud.Visible && ShowHidden.IsChecked != true) root.Canvas.Visibility = Visibility.Hidden;
            }
        }
        if (visuals.FirstOrDefault(visual => visual.ComponentId == 0 && visual.Node.NodeId == 5 && visual.Node.NodeType == 3) is { } label)
        {
            bool show = !UsesActionBarConfiguration || actionBarConfiguration!.ShowBarNumbers != false;
            label.Canvas.Visibility = show ? Visibility.Visible : Visibility.Hidden;
            if (show) SetGameText(label, GameUiFont.HotbarNumber(page, actionBarConfiguration?.IsShared(page) == true), 0, 18, 0xffffffff, 0xffa9603c);
        }
    }

    private void ActionBarKeyStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsActionBarPreview || !UsesActionBarConfiguration) return;
        foreach (var (bar, slot, node) in actionBarKeyLabels)
            UpdateActionBarKeyLabel(bar, slot, node);
    }

    private void UpdateActionBarKeyLabel(int bar, int slot, LayoutNode node)
    {
        bool useInternationalStyle = ActionBarKeyStyle.SelectedIndex != 1;
        if (actionBarConfiguration?.KeyLabel(bar, slot, useInternationalStyle) is not { Length: > 0 } text) return;
        int font = useInternationalStyle || actionBarConfiguration.KeyBindings(bar, slot)[0].Modifiers == 0 ? 1 : 0;
        node.Canvas.Visibility = Visibility.Visible;
        SetGameText(node, text, font, 12, 0xffffffff, 0xff333333);
    }

    private void ShowActionBarMacroIndicator(ActionBarSlotVisual slot)
    {
        if (!slot.Nodes.TryGetValue(2, out var indicator) || !slot.Nodes.TryGetValue(3, out var image)) return;
        indicator.Canvas.Visibility = image.Canvas.Visibility = Visibility.Visible;
        if (!timelines.TryGetValue(indicator.Node.TimelineId, out var timeline) ||
            timeline.Labels.FirstOrDefault(label => label.Id == 101) is not { } active ||
            !timelines.TryGetValue(image.Node.TimelineId, out var childTimeline)) return;
        var pose = childTimeline.Sample(active.Frame);
        image.SetInitialPose(pose);
        if (image.Image != null && image.Node.Node is Lumina.Data.Parsing.Uld.NodeData.ImageNode data)
            image.Image.Source = Crop(data.PartListId, pose.PartId ?? data.PartId);
    }

    private void ActionBarZoomChanged(object sender, SelectionChangedEventArgs e) { if (!updatingActionBarChoices) UpdateActionBarZoom(); }
    private void ActionBarViewportChanged(object sender, SizeChangedEventArgs e) => UpdateActionBarZoom();
    private void UpdateActionBarZoom()
    {
        if (PreviewCanvas == null || ActionBarZoom == null) return;
        double scale = 1;
        if (ShowsActionBarHud && IsActionBarPreview)
            scale = ActionBarZoom.SelectedIndex switch
            {
                1 => 1, 2 => 1.5, 3 => 2,
                _ => Math.Min(1, Math.Min(Math.Max(1, PreviewScroll.ActualWidth - 20) / Math.Max(1, PreviewCanvas.Width),
                    Math.Max(1, PreviewScroll.ActualHeight - 20) / Math.Max(1, PreviewCanvas.Height)))
            };
        PreviewCanvas.LayoutTransform = new ScaleTransform(scale, scale);
        PreviewCanvas.Margin = new Thickness(ShowsActionBarHud && IsActionBarPreview ? 0 : 16);
    }

    private void QueueActionBarIcons()
    {
        QueueActionBarGauges();
        QueueActionDetailWarmup();
        var request = ++actionBarIconRevision;
        var wasLoading = loadingActionBarIcons;
        if (!IsActionBarPreview || !UsesActionBarConfiguration || source is not { } game || stopped)
        {
            loadingActionBarIcons = false;
            if (wasLoading && IsActionBarPreview) Render();
            return;
        }
        var keys = CurrentActionBarSlots().Where(slot => slot.Type != 0).Select(slot => (slot.Type, slot.Id));
        if (preferredActionBarJob == 38) keys = keys.Concat(DancerPreviewActions.Select(id => ((byte)1, id)));
        else if (preferredActionBarJob == 25) keys = keys.Append(((byte)1, 25797u));
        var missing = keys.Distinct()
            .Where(key => !actionBarIcons.ContainsKey(key)).ToArray();
        loadingActionBarIcons = missing.Length > 0;
        if (wasLoading != loadingActionBarIcons) Render();
        if (missing.Length == 0) return;
        _ = LoadActionBarIconsAsync(game, actionBarConfiguration!, missing, request, sourceLifetime.Token);
    }

    private async Task LoadActionBarIconsAsync(LocalGameSource game, ActionBarConfiguration configuration, (byte Type, uint Id)[] commands, int request, CancellationToken token)
    {
        try
        {
            var loaded = await ReadTracked(() => commands.Select(command =>
            {
                token.ThrowIfCancellationRequested();
                var description = game.DescribeActionBarCommand(command.Type, command.Id);
                if (command.Type == 7 && configuration.MacroIconCommand(command.Id) is { } macro)
                {
                    description = macro.CompletionGroup switch
                    {
                        55 when macro.CompletionKey is { } id => game.DescribeActionBarCommand(10, id),
                        56 or 69 when macro.CompletionKey is { } id => game.DescribeActionBarCommand(1, id),
                        22 when macro.CompletionKey is { } id => game.DescribeActionBarAutoTranslatedMacroIcon(macro.Category, 22, id),
                        _ => game.DescribeActionBarMacroIcon(macro.Category, macro.CompletionGroup is { } group && macro.CompletionKey is { } key
                            ? game.ReadActionBarCompletionName(group, key) ?? macro.Name : macro.Name)
                    };
                }
                uint iconId = description?.IconId is > 0 ? description.IconId : configuration.ProfileIconId(command.Type, command.Id) ?? 0;
                var name = description == null ? $"类型 {command.Type} · ID {command.Id}（图标未解析）" : $"{description.Name} · {description.TypeLabel}";
                if (description == null && iconId > 0) name = command.Type switch { 7 => "宏", 15 => "装备套装", _ => name };
                bool highQuality = description?.HighQuality == true;
                if (highQuality) name += " · HQ";
                var texture = iconId == 0 ? null : (highQuality ? game.ReadHighQualityIcon(iconId) : null) ?? game.ReadCreatorIcon(iconId);
                BitmapSource? bitmap = null;
                if (texture != null)
                {
                    bitmap = BitmapSource.Create(texture.Width, texture.Height, 96, 96, PixelFormats.Bgra32, null, texture.Bgra32, texture.Width * 4);
                    bitmap.Freeze();
                }
                return (Key: command, Icon: new ActionBarIcon(bitmap, name));
            }).ToArray());
            if (request != actionBarIconRevision || !ReferenceEquals(source, game) || !ReferenceEquals(actionBarConfiguration, configuration) || token.IsCancellationRequested || stopped) return;
            foreach (var item in loaded) actionBarIcons[item.Key] = item.Icon;
            loadingActionBarIcons = false;
            if (IsActionBarPreview) Render();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (request != actionBarIconRevision) return;
            loadingActionBarIcons = false;
            Status.Text = "快捷栏图标读取失败：" + ex.Message;
            if (IsActionBarPreview) Render();
        }
    }
}
