using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UldNode = Lumina.Data.Parsing.Uld.UldRoot.NodeData;
using ImageNode = Lumina.Data.Parsing.Uld.NodeData.ImageNode;

namespace FFXIVPatchParser.Desktop;

public partial class UldBrowser
{
    private const string ActionDetailLayout = "ui/uld/actiondetail.uld";
    private const string StatusDetailLayout = "ui/uld/status.uld";
    private const string DefaultActionDetailIcon = "ui/icon/000000/000405.tex";
    private const string EmptyActionDetail = "输入技能、状态、特性或职业的 ID 查看详情。";
    private sealed record ActionDetailIconLayout(BitmapSource? Frame, Rect IconBounds, Rect FrameBounds);
    private sealed record ActionDetailPreview(GameActionDetail Detail, BitmapSource? Icon, ActionDetailIconLayout? Layout, BitmapSource? UnlockJobIcon);
    private sealed record ActionDetailHoverTarget(Canvas Slot, Func<uint> Action, string? KeyLabel);
    private readonly Dictionary<(GameActionDetailKind Kind, uint Id, int Theme, uint Job), Task<ActionDetailPreview?>> actionDetails = [];
    private readonly Dictionary<int, Task<ActionDetailIconLayout?>> actionDetailIconLayouts = [];
    private int actionDetailRevision;
    private int actionDetailWarmRevision;
    private bool settingActionDetailInput;
    private ActionDetailHoverTarget? actionDetailHoverTarget;
    private uint hoveredActionId;

    private void ResetActionDetails()
    {
        actionDetails.Clear();
        actionDetailIconLayouts.Clear();
        actionDetailRevision++;
        actionDetailWarmRevision++;
        CloseActionDetailHover();
        if (ActionDetailContent != null) ActionDetailContent.Content = EmptyActionDetail;
        SetActionDetailResource(null);
    }

    private Task<ActionDetailPreview?> LoadActionDetail(GameActionDetailKind kind, uint id)
    {
        if (source is not { } game || stopped) return Task.FromResult<ActionDetailPreview?>(null);
        var key = (Kind: kind, Id: id, Theme: Theme.SelectedIndex, Job: (uint)Math.Max(0, preferredActionBarJob));
        if (actionDetails.TryGetValue(key, out var pending) && !pending.IsFaulted && !pending.IsCanceled) return pending;
        if (actionDetails.Count >= 384) actionDetails.Clear();
        var token = sourceLifetime.Token;
        return actionDetails[key] = LoadAsync();

        async Task<ActionDetailPreview?> LoadAsync()
        {
            var preview = await ReadTracked<ActionDetailPreview?>(() =>
            {
                token.ThrowIfCancellationRequested();
                var detail = TryReadActionDetailAsset(() => game.ReadActionDetail(kind, id, key.Theme, key.Job, includeUnnamed: true)) ??
                    new(kind, id, "", 0, DetailKindLabel(kind), 0, null, null, null, null, null, [], false);
                var icon = TryReadActionDetailAsset(() => ActionDetailCard.ReadIcon(game, detail.Icon));
                if (icon == null && kind == GameActionDetailKind.Action)
                    icon = DecodeTexture(game, DefaultActionDetailIcon, out _);
                return new(detail, icon, null, detail.Level > 0
                    ? TryReadActionDetailAsset(() => ActionDetailCard.ReadIcon(game, detail.UnlockJobIcon)) : null);
            });
            token.ThrowIfCancellationRequested();
            if (preview?.Icon == null || kind == GameActionDetailKind.Status) return preview;
            if (!actionDetailIconLayouts.TryGetValue(key.Theme, out var layout))
                actionDetailIconLayouts[key.Theme] = layout = ReadTracked(() => TryReadActionDetailAsset(() => ReadActionDetailIconLayout(game, key.Theme)));
            return preview with { Layout = await layout };
        }
    }

    private static T? TryReadActionDetailAsset<T>(Func<T?> read) where T : class
    {
        try { return read(); }
        catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or NotSupportedException or
            ArgumentException or IndexOutOfRangeException or OverflowException or FormatException or InvalidCastException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
    }

    private static ActionDetailIconLayout? ReadActionDetailIconLayout(LocalGameSource game, int theme)
    {
        if (!game.UldAssetExists(ActionDetailLayout)) return null;
        var file = game.ReadUld(ActionDetailLayout);
        var owner = file.WidgetData.Nodes.FirstOrDefault(node => node.NodeId == 4 && node.NodeType > 1000);
        var nodes = file.Components.FirstOrDefault(component => component.Id == owner.NodeType).Nodes;
        if (nodes == null || nodes.FirstOrDefault(node => node.NodeId == 20) is not { NodeId: 20, Node: ImageNode } icon ||
            nodes.FirstOrDefault(node => node.NodeId == 18) is not { NodeId: 18, Node: ImageNode originalFrame } frame) return null;

        var sourceParts = file.Parts.FirstOrDefault(list => list.Id == originalFrame.PartListId).Parts;
        if (sourceParts == null || originalFrame.PartId >= sourceParts.Length) return null;
        var sourcePart = sourceParts[originalFrame.PartId];
        var sheet = file.AssetData.FirstOrDefault(asset => asset.Id == sourcePart.TextureId);
        BitmapSource? frameBitmap = null;
        if (sheet.Path != null)
        {
            var path = new string(sheet.Path).TrimEnd('\0');
            if (theme > 0 && path.StartsWith("ui/uld/", StringComparison.OrdinalIgnoreCase) &&
                (sheet.ThemeSupportBitmask & (1 << (theme - 1))) != 0)
            {
                var themed = $"ui/uld/img{theme:D2}/" + path[7..];
                if (game.UldAssetExists(themed)) frameBitmap = DecodeTexture(game, themed, out _);
            }
            frameBitmap ??= DecodeTexture(game, path, out _);
            if (frameBitmap != null)
                frameBitmap = CropUld(file, new Dictionary<uint, BitmapSource> { [sheet.Id] = frameBitmap }, [],
                    originalFrame.PartListId, originalFrame.PartId);
        }
        return new(frameBitmap, Bounds(icon), Bounds(frame));

        Rect Bounds(UldNode node)
        {
            double x = node.X, y = node.Y;
            var parent = node.ParentId;
            for (int hops = 0; parent > 0 && hops < nodes.Length; hops++)
            {
                var ancestor = nodes.FirstOrDefault(candidate => candidate.NodeId == parent);
                x += ancestor.X;
                y += ancestor.Y;
                parent = ancestor.ParentId;
            }
            return new Rect(x, y, node.W, node.H);
        }
    }

    private async void ActionDetailKindChanged(object sender, SelectionChangedEventArgs e)
    {
        await RefreshActionDetailAsync();
    }

    private async void ActionDetailIdChanged(object sender, TextChangedEventArgs e)
    {
        await RefreshActionDetailAsync(debounce: true);
    }

    private bool TryGetActionDetailId(out uint id) =>
        uint.TryParse(ActionDetailId.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out id);

    private async void StepActionDetailId(object sender, RoutedEventArgs e)
    {
        if (ActionDetailKind.SelectedIndex < 0 || !TryGetActionDetailId(out var id)) return;
        bool previous = ReferenceEquals(sender, PreviousActionDetailId);
        if (previous ? id == 0 : id == uint.MaxValue) return;
        await ShowActionDetail((GameActionDetailKind)ActionDetailKind.SelectedIndex, previous ? id - 1 : id + 1);
    }

    private async Task RefreshActionDetailAsync(bool debounce = false)
    {
        if (settingActionDetailInput || ActionDetailContent == null || ActionDetailId == null ||
            ActionDetailKind.SelectedIndex < 0) return;

        int request = ++actionDetailRevision;
        SetActionDetailResource(null);
        bool validId = TryGetActionDetailId(out var id);
        UpdateActionDetailNavigation(validId, id);
        if (!validId)
        {
            ActionDetailContent.Content = string.IsNullOrWhiteSpace(ActionDetailId.Text)
                ? EmptyActionDetail : "请输入十进制数据行 ID。";
            return;
        }

        var kind = (GameActionDetailKind)ActionDetailKind.SelectedIndex;
        ActionDetailContent.Content = "正在读取详情…";
        if (debounce) await Task.Delay(180);
        if (request == actionDetailRevision) await DisplayActionDetailAsync(kind, id, request);
    }

    private void UpdateActionDetailNavigation(bool validId, uint id)
    {
        PreviousActionDetailId.IsEnabled = validId && id > 0;
        NextActionDetailId.IsEnabled = validId && id < uint.MaxValue;
    }

    internal async Task OpenResearchActionDetailAsync(GameActionDetailKind kind, uint id)
    {
        var game = source;
        await OpenUldAsync(kind == GameActionDetailKind.Status ? StatusDetailLayout : ActionDetailLayout);
        if (game != null && ReferenceEquals(source, game)) await ShowActionDetail(kind, id);
    }

    private async Task ShowActionDetail(GameActionDetailKind kind, uint id)
    {
        ActionDetailTab.IsSelected = true;
        settingActionDetailInput = true;
        try
        {
            ActionDetailKind.SelectedIndex = (int)kind;
            ActionDetailId.Text = id.ToString(CultureInfo.InvariantCulture);
            UpdateActionDetailNavigation(ActionDetailKind.SelectedIndex >= 0, id);
        }
        finally { settingActionDetailInput = false; }
        int request = ++actionDetailRevision;
        SetActionDetailResource(null);
        ActionDetailContent.Content = "正在读取详情…";
        await DisplayActionDetailAsync(kind, id, request);
    }

    private async Task DisplayActionDetailAsync(GameActionDetailKind kind, uint id, int request)
    {
        try
        {
            var result = await LoadActionDetail(kind, id);
            if (request != actionDetailRevision) return;
            ActionDetailContent.Content = result == null ? $"找不到{DetailKindLabel(kind)} #{id}。" : MakeActionDetailCard(result);
            if (result != null) SetActionDetailResource(kind == GameActionDetailKind.Status ? StatusDetailLayout : ActionDetailLayout);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (request == actionDetailRevision) ActionDetailContent.Content = "读取详情失败：" + ex.Message;
        }
    }

    private void SetActionDetailResource(string? path)
    {
        if (ActionDetailResourceButton == null) return;
        ActionDetailResourceButton.Tag = path;
        ActionDetailResourceButton.IsEnabled = path != null;
        ActionDetailResourceButton.ToolTip = path;
    }

    private Action CaptureActionDetailView()
    {
        if (!ActionDetailTab.IsSelected) return () => { };
        double horizontal = ActionDetailScroll.HorizontalOffset;
        double vertical = ActionDetailScroll.VerticalOffset;
        return () =>
        {
            ActionDetailScroll.ScrollToHorizontalOffset(horizontal);
            ActionDetailScroll.ScrollToVerticalOffset(vertical);
        };
    }

    private async void OpenActionDetailResource(object sender, RoutedEventArgs e)
    {
        if (ActionDetailResourceButton.Tag is not string path) return;
        await OpenUldAsync(path);
        if (string.Equals(loadedUld, path, StringComparison.OrdinalIgnoreCase)) UldLayoutTab.IsSelected = true;
    }

    private void AttachActionDetailHover(Canvas slot, Func<uint> selectAction, string? keyLabel)
    {
        slot.ClearValue(ToolTipProperty);
        slot.MouseEnter += (_, _) =>
        {
            CloseActionDetailHover();
            actionDetailHoverTarget = new(slot, selectAction, keyLabel);
            RefreshActionDetailHover();
        };
        slot.MouseLeave += (_, _) =>
        {
            if (ReferenceEquals(slot, actionDetailHoverTarget?.Slot)) CloseActionDetailHover();
        };
    }

    private void CloseActionDetailHover()
    {
        actionDetailHoverTarget = null;
        hoveredActionId = 0;
        if (ActionDetailHover == null) return;
        ActionDetailHover.IsOpen = false;
        ActionDetailHover.Child = null;
        ActionDetailHover.PlacementTarget = null;
    }

    private async void RefreshActionDetailHover()
    {
        if (actionDetailHoverTarget is not { } target) return;
        uint id = target.Action();
        if (id == hoveredActionId) return;
        hoveredActionId = id;
        ActionDetailHover.IsOpen = false;
        ActionDetailHover.Child = null;
        var game = source;
        try
        {
            var data = await LoadActionDetail(GameActionDetailKind.Action, id);
            if (data == null || !ReferenceEquals(target, actionDetailHoverTarget) || id != hoveredActionId || !ReferenceEquals(game, source)) return;
            ActionDetailHover.PlacementTarget = target.Slot;
            ActionDetailHover.CustomPopupPlacementCallback = PlaceActionDetail;
            ActionDetailHover.Child = MakeActionDetailCard(data, hover: true, target.KeyLabel);
            ActionDetailHover.IsOpen = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* 手动详情页会显示读取错误。 */ }
    }

    private void QueueActionDetailWarmup()
    {
        int request = ++actionDetailWarmRevision;
        if (!IsActionBarPreview || !UsesActionBarConfiguration || stopped || source == null) return;
        var actions = renderedActionBarSlots.Where(slot => slot.Command.Type == 1).Select(slot => slot.Command.Id);
        if (preferredActionBarJob == 38) actions = actions.Concat(DancerPreviewActions);
        else if (preferredActionBarJob == 25) actions = actions.Append(25797u);
        _ = WarmAsync(actions.Distinct().ToArray());

        async Task WarmAsync(uint[] ids)
        {
            foreach (uint id in ids)
            {
                if (request != actionDetailWarmRevision || stopped || !IsActionBarPreview) return;
                try { await LoadActionDetail(GameActionDetailKind.Action, id); }
                catch (OperationCanceledException) { return; }
                catch (Exception) { /* 跳过单条不可预读的记录。 */ }
            }
        }
    }

    private static string DetailKindLabel(GameActionDetailKind kind) => kind switch
    {
        GameActionDetailKind.Action => "技能", GameActionDetailKind.Status => "状态", GameActionDetailKind.Trait => "特性",
        GameActionDetailKind.ClassJob => "职业", _ => "详情"
    };

    private static CustomPopupPlacement[] PlaceActionDetail(Size popup, Size target, Point _) =>
    [
        new(new Point(target.Width + 9, Math.Min(0, target.Height - popup.Height)), PopupPrimaryAxis.Vertical),
        new(new Point(-popup.Width - 9, Math.Min(0, target.Height - popup.Height)), PopupPrimaryAxis.Vertical),
        new(new Point(0, -popup.Height - 9), PopupPrimaryAxis.Horizontal),
        new(new Point(0, target.Height + 9), PopupPrimaryAxis.Horizontal)
    ];

    private static FrameworkElement DrawActionDetailIcon(ActionDetailPreview preview)
    {
        if (preview.Layout is not { } layout)
            return new Image { Source = preview.Icon, Width = 40, Height = 40, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top };

        var bounds = layout.IconBounds;
        if (layout.Frame != null) bounds.Union(layout.FrameBounds);
        var icon = new Canvas { Width = bounds.Width, Height = bounds.Height, VerticalAlignment = VerticalAlignment.Top };
        Add(preview.Icon, layout.IconBounds);
        if (layout.Frame != null) Add(layout.Frame, layout.FrameBounds);
        return icon;

        void Add(BitmapSource? source, Rect rect)
        {
            var image = new Image { Source = source, Width = rect.Width, Height = rect.Height, Stretch = Stretch.Fill };
            Canvas.SetLeft(image, rect.Left - bounds.Left);
            Canvas.SetTop(image, rect.Top - bounds.Top);
            icon.Children.Add(image);
        }
    }

    private FrameworkElement MakeActionDetailCard(ActionDetailPreview preview, bool hover = false, string? keyLabel = null) =>
        ActionDetailCard.Create(preview.Detail, preview.Icon == null ? null : DrawActionDetailIcon(preview), compact: true, keyLabel,
            hover ? null : async reference => await ShowActionDetail(reference.Kind, reference.Id), preview.UnlockJobIcon,
            showFullDescription: !hover);
}
