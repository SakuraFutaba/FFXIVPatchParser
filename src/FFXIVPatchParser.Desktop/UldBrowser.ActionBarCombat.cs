using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Nodes = Lumina.Data.Parsing.Uld.NodeData;

namespace FFXIVPatchParser.Desktop;

public partial class UldBrowser
{
    private readonly Stopwatch actionBarCombatClock = new();
    private DispatcherTimer? actionBarCombatTimer;
    private bool actionBarCombatStarted;
    private readonly ActionBarCombatState actionBarCombat = new();
    private LocalGameSource? combatActionSource;
    private readonly Dictionary<uint, GameActionBarAction?> combatActions = [];
    private readonly Dictionary<ActionBarSlotVisual, int> combatRecastNumbers = [];
    private readonly Dictionary<ActionBarSlotVisual, int> combatChargeNumbers = [];

    partial void OnActionBarCombatActionResolved(uint actionId, double now);
    partial void CheckActionBarConditionalHighlight(uint actionId, uint statusId, double now, ref bool highlighted);
    partial void UpdateActionBarCombatCast(string? actionName, double elapsedSeconds, double durationSeconds);
    partial void CheckActionBarGaugeTimers(double now, ref bool active);

    private GameActionBarAction? GetActionBarCombatAction(uint actionId)
    {
        if (!ReferenceEquals(combatActionSource, source))
        {
            ResetActionBarCombat();
            combatActions.Clear();
            combatActionSource = source;
        }
        if (!combatActions.TryGetValue(actionId, out var action))
            combatActions[actionId] = action = source?.ReadActionBarAction(actionId);
        return action;
    }

    private bool TryUseActionBarCombatAction(uint actionId)
    {
        if (!IsActionBarPreview || !UsesActionBarConfiguration || GetActionBarCombatAction(actionId) is not { } action)
            return false;
        if (preferredActionBarJob == 25 && blackMageHud.Firestarter && action.Id == 152)
            action = action with { CastSeconds = 0 };
        var now = actionBarCombatClock.Elapsed.TotalSeconds;
        AdvanceActionBarCombat(now);
        if (!actionBarCombat.TryUse(action, now)) return false;
        actionBarCombatStarted = true;
        if (action.CastSeconds == 0) OnActionBarCombatActionResolved(actionId, now);
        ResumeActionBarCombat();
        PublishActionBarCombat(now);
        return true;
    }

    private void AdvanceActionBarCombat(double now)
    {
        if (actionBarCombat.CompleteCast(now) is { } action)
            OnActionBarCombatActionResolved(action.Id, now);
    }

    private void PublishActionBarCombat(double now)
    {
        if (actionBarCombat.Cast is { } cast)
            UpdateActionBarCombatCast(cast.Action.Name, now - cast.Start, cast.Action.CastSeconds);
        else UpdateActionBarCombatCast(null, 0, 0);
        UpdateActionBarGaugePreview(now);
        ApplyActionBarCooldownPreview();
    }

    private void ResumeActionBarCombat()
    {
        if (!actionBarCombatStarted || !IsActionBarPreview || !UsesActionBarConfiguration || !IsVisible || !IsLoaded || stopped) return;
        actionBarCombatClock.Start();
        if (actionBarCombatTimer == null)
        {
            actionBarCombatTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1d / 30) };
            actionBarCombatTimer.Tick += (_, _) =>
            {
                if (!IsVisible || !IsLoaded || !IsActionBarPreview || stopped)
                {
                    PauseActionBarCombat();
                    return;
                }
                var now = actionBarCombatClock.Elapsed.TotalSeconds;
                AdvanceActionBarCombat(now);
                PublishActionBarCombat(now);
                if (!HasActiveActionBarCombat(now)) actionBarCombatTimer?.Stop();
            };
        }
        if (HasActiveActionBarCombat(actionBarCombatClock.Elapsed.TotalSeconds)) actionBarCombatTimer.Start();
    }

    private bool HasActiveActionBarCombat(double now)
    {
        bool active = actionBarCombat.HasTimers(now);
        CheckActionBarGaugeTimers(now, ref active);
        return active;
    }

    private void PauseActionBarCombat()
    {
        actionBarCombatClock.Stop();
        actionBarCombatTimer?.Stop();
    }

    private void ResetActionBarCombat()
    {
        PauseActionBarCombat();
        actionBarCombatStarted = false;
        actionBarCombatClock.Reset();
        actionBarCombat.Reset();
        InvalidateActionBarCombatVisuals();
        UpdateActionBarCombatCast(null, 0, 0);
    }

    private void InvalidateActionBarCombatVisuals()
    {
        combatRecastNumbers.Clear();
        combatChargeNumbers.Clear();
    }

    private bool HasActionBarCombatRecast(ActionBarRenderedSlot slot) => actionBarCombatStarted && slot.Command.Type == 1 &&
        GetActionBarCombatAction(EffectiveActionBarSlotAction(slot)) is { } action &&
        actionBarCombat.GetRecast(action, actionBarCombatClock.Elapsed.TotalSeconds) != null;

    private void ApplyActionBarCombatOverlays()
    {
        if (!IsActionBarPreview || !UsesActionBarConfiguration) return;
        var now = actionBarCombatClock.Elapsed.TotalSeconds;
        foreach (var slot in renderedActionBarSlots)
        {
            if (slot.Command.Type != 1 || GetActionBarCombatAction(EffectiveActionBarSlotAction(slot)) is not { } action) continue;
            ApplyActionBarCombatCharges(slot.Visual, action, now);
            if (!actionBarCombatStarted) continue;
            var highlight = actionBarCombat.IsComboReady(action, now);
            // 条件高亮依赖职业量谱或状态，独立于普通连击的 30 秒窗口。
            if (!highlight) CheckActionBarConditionalHighlight(action.Id, action.ProcStatusId, now, ref highlight);
            ApplyActionBarCombatHighlight(slot.Visual, highlight, now);
            ApplyActionBarCombatRecast(slot.Visual, action, now);
        }
    }

    private void ApplyActionBarCombatCharges(ActionBarSlotVisual slot, GameActionBarAction action, double now)
    {
        // 客户端把当前层数直接写入图标节点 #10 的 PartId，0 层使用红色图块。
        if (!slot.Nodes.TryGetValue(10, out var number) || number.Image is not { } image ||
            number.Node.Node is not Nodes.ImageNode data) return;
        if (action.MaxCharges < 2)
        {
            combatChargeNumbers.Remove(slot);
            number.Canvas.Visibility = Visibility.Hidden;
            return;
        }

        var charges = actionBarCombat.GetCharges(action, now);
        if (combatChargeNumbers.TryGetValue(slot, out var old) && old == charges) return;
        image.Source = Crop(data.PartListId, (uint)charges);
        number.IsDynamicImage = true;
        number.Canvas.Visibility = image.Source == null ? Visibility.Hidden : Visibility.Visible;
        combatChargeNumbers[slot] = charges;
    }

    private void ApplyActionBarCombatRecast(ActionBarSlotVisual slot, GameActionBarAction action, double now)
    {
        if (actionBarCombat.GetRecast(action, now) is not { } recast)
        {
            if (combatRecastNumbers.Remove(slot) && !cooldownTextSeconds.ContainsKey(slot)) ApplyActionBarCooldown(slot, 0);
            return;
        }

        var elapsed = recast.Duration - recast.Remaining;
        var completion = (uint)Math.Clamp(Math.Round(elapsed * 30 - recast.Duration * 30), 0, 22);
        ApplyActionBarCooldown(slot, elapsed * 100 / recast.Duration, completion);
        var seconds = (int)Math.Ceiling(Math.Max(0, recast.Remaining));
        if (slot.Nodes.TryGetValue(8, out var number))
        {
            number.Canvas.Visibility = seconds > 0 && !recast.HasCharge ? Visibility.Visible : Visibility.Hidden;
            if (number.Canvas.Visibility == Visibility.Visible &&
                (!combatRecastNumbers.TryGetValue(slot, out var old) || old != seconds))
                SetGameText(number, seconds.ToString(), 3, 24, 0xffffffff, 0xff000000, 40, 35, 4, 7, 4);
        }
        combatRecastNumbers[slot] = seconds;
    }

    private void ApplyActionBarCombatHighlight(ActionBarSlotVisual slot, bool enabled, double now)
    {
        // AtkComponentIcon 的 ComboBorder 使用图标组件的数据节点 #12，动画起点是标签 26。
        if (!slot.Nodes.TryGetValue(12, out var border)) return;
        border.Canvas.Visibility = enabled ? Visibility.Visible : Visibility.Hidden;
        if (!enabled || !slot.Nodes.TryGetValue(13, out var gloss) ||
            !timelines.TryGetValue(border.Node.TimelineId, out var parent) ||
            parent.Labels.FirstOrDefault(label => label.Id == 26) is not { } start ||
            !timelines.TryGetValue(gloss.Node.TimelineId, out var animation)) return;
        var loop = Math.Max(1, (int)animation.End - (int)start.Frame + 1);
        var frame = start.Frame + (uint)((int)Math.Floor(now * 30) % loop);
        var visible = animation.TrySample(frame, out var pose);
        gloss.Canvas.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
        if (!visible) return;
        gloss.Apply(pose);
        if (pose.PartId is { } part && gloss.Image is { } image && gloss.Node.Node is Nodes.ImageNode node)
            image.Source = Crop(node.PartListId, part);
    }
}
