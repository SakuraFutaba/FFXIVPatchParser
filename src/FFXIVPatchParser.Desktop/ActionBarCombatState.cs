namespace FFXIVPatchParser.Desktop;

internal sealed class ActionBarCombatState
{
    private const double ComboWindow = 30;
    private const double CompletionAnimation = 22d / 30;
    private readonly Dictionary<byte, Cooldown> groups = [];
    private readonly Dictionary<uint, Cooldown> ungrouped = [];
    private uint comboActionId;
    private double comboExpires;

    private readonly record struct Cooldown(double FullAt, double Duration);
    internal readonly record struct Casting(GameActionBarAction Action, double Start);
    internal readonly record struct Recast(double Remaining, double Duration, bool HasCharge);
    internal Casting? Cast { get; private set; }

    internal bool TryUse(GameActionBarAction action, double now)
    {
        if (Cast != null || GetRecast(action, now) is { Remaining: > 0, HasCharge: false }) return false;
        if (action.RecastSeconds > 0)
        {
            var previous = GetPrimary(action);
            var rechargedAt = action.MaxCharges > 1 && previous.FullAt > now ? previous.FullAt : now;
            var cooldown = new Cooldown(rechargedAt + action.RecastSeconds, action.RecastSeconds);
            if (action.CooldownGroup == 0) ungrouped[action.Id] = cooldown;
            else groups[action.CooldownGroup] = cooldown;
        }
        if (action.AdditionalRecastSeconds > 0)
            groups[action.AdditionalCooldownGroup] = new(now + action.AdditionalRecastSeconds, action.AdditionalRecastSeconds);
        if (action.CastSeconds > 0) Cast = new(action, now);
        else ResolveCombo(action, now);
        return true;
    }

    internal GameActionBarAction? CompleteCast(double now)
    {
        if (Cast is not { } cast || now < cast.Start + cast.Action.CastSeconds) return null;
        Cast = null;
        ResolveCombo(cast.Action, now);
        return cast.Action;
    }

    internal bool IsComboReady(GameActionBarAction action, double now) =>
        action.ComboActionId != 0 && action.ComboActionId == comboActionId && now < comboExpires;

    internal bool HasTimers(double now) => Cast != null || comboExpires > now ||
        groups.Values.Any(cooldown => cooldown.FullAt + CompletionAnimation > now) ||
        ungrouped.Values.Any(cooldown => cooldown.FullAt + CompletionAnimation > now);

    internal int GetCharges(GameActionBarAction action, double now)
    {
        var cooldown = GetPrimary(action);
        return cooldown.Duration <= 0 ? action.MaxCharges :
            Math.Clamp(action.MaxCharges - (int)Math.Ceiling((cooldown.FullAt - now) / cooldown.Duration), 0, action.MaxCharges);
    }

    internal Recast? GetRecast(GameActionBarAction action, double now)
    {
        var primary = Measure(GetPrimary(action), now, action.MaxCharges);
        var additional = action.AdditionalRecastSeconds > 0
            ? Measure(groups.GetValueOrDefault(action.AdditionalCooldownGroup), now, 1) : null;
        if (additional is { Remaining: > 0 } shared &&
            (primary is not { Remaining: > 0, HasCharge: false } main || shared.Remaining > main.Remaining))
            return shared;
        return primary ?? additional;
    }

    internal void Reset()
    {
        groups.Clear();
        ungrouped.Clear();
        comboActionId = 0;
        comboExpires = 0;
        Cast = null;
    }

    private Cooldown GetPrimary(GameActionBarAction action) => action.CooldownGroup == 0
        ? ungrouped.GetValueOrDefault(action.Id) : groups.GetValueOrDefault(action.CooldownGroup);

    private static Recast? Measure(Cooldown cooldown, double now, byte charges)
    {
        if (cooldown.Duration <= 0) return null;
        var remaining = cooldown.FullAt - now;
        if (remaining <= -CompletionAnimation) return null;
        if (remaining <= 0) return new(remaining, cooldown.Duration, true);
        var recharging = Math.Max(1, (int)Math.Ceiling(remaining / cooldown.Duration));
        var next = remaining - (recharging - 1) * cooldown.Duration;
        return new(next, cooldown.Duration, recharging < charges);
    }

    private void ResolveCombo(GameActionBarAction action, double now)
    {
        if (action.PreservesCombo) return;
        comboActionId = action.ComboActionId == 0 || IsComboReady(action, now) ? action.Id : 0;
        comboExpires = now + ComboWindow;
    }
}
