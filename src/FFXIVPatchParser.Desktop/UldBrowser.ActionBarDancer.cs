using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FFXIVPatchParser.Desktop;

public partial class UldBrowser
{
    private static readonly uint[] DancerFinishActions = [16003, 16191, 16192, 16004, 16193, 16194, 16195, 16196];
    private static readonly uint[] DancerPreviewActions = [15999, 16000, 16001, 16002, .. DancerFinishActions, 25790, 36984, 36985];
    private IReadOnlyDictionary<uint, uint> danceStepRules = new Dictionary<uint, uint>();

    private sealed class DancerHudState
    {
        private readonly Dictionary<uint, double> statuses = [];
        public uint[] Steps { get; private set; } = [];
        public int Performed { get; private set; }
        public double DanceEnd { get; private set; }
        public int Feathers { get; private set; }
        public int Esprit { get; private set; }

        public bool Has(uint status, double now) => statuses.GetValueOrDefault(status) > now;
        public double Remaining(uint status, double now) => Math.Max(0, statuses.GetValueOrDefault(status) - now);
        public bool Dancing(double now) => Steps.Length != 0 && DanceEnd > now;
        public bool HasTimers(double now) => DanceEnd > now || statuses.Values.Any(expiration => expiration > now);
        private bool Symmetry(double now) => Has(2693, now) || Has(3017, now);
        private bool Flow(double now) => Has(2694, now) || Has(3018, now);

        public void Reset()
        {
            statuses.Clear();
            Steps = [];
            Performed = Feathers = Esprit = 0;
            DanceEnd = 0;
        }

        public uint Replace(uint action, double now, IReadOnlyDictionary<uint, uint> rules)
        {
            if (action == 15997 && Has(3868, now)) return 36984;
            if (action == 15998 && Has(2698, now)) return 25790;
            if (action == 16005 && Esprit >= 50 && Has(3869, now)) return 36985;
            if (!Dancing(now)) return action;
            if (action == 15997 && Steps.Length == 2) return DancerFinishActions[Performed];
            if (action == 15998 && Steps.Length == 4) return DancerFinishActions[3 + Performed];
            return rules.GetValueOrDefault(action, action);
        }

        public bool CanUse(uint action, double now)
        {
            if (Dancing(now))
                return action is >= 15999 and <= 16002 or 16010 or 16012 or 16015 or 3 or 7557 || DancerFinishActions.Contains(action);
            return action switch
            {
                15991 or 15995 => Symmetry(now), 15992 or 15996 => Flow(now),
                16007 or 16008 => Feathers > 0, 16009 => Has(1820, now), 16005 or 36985 => Esprit >= 50,
                25790 => Has(2698, now), 25791 => Has(2699, now), 25792 => Has(2700, now), 36983 => Has(3867, now),
                _ => true
            };
        }

        public bool Highlight(uint action, double now) => action switch
        {
            >= 15999 and <= 16002 => Dancing(now) && Performed < Steps.Length && Steps[Performed] == action,
            15991 or 15992 or 15995 or 15996 or 16009 or 25790 or 25791 or 25792 or 36983 => CanUse(action, now),
            _ => false
        };

        public void Apply(uint action, double now)
        {
            void Set(uint status, double seconds) => statuses[status] = now + seconds;
            void GainEsprit(int gain) => Esprit = Math.Clamp(Esprit + gain, 0, 100);

            if (action is 15997 or 15998)
            {
                var steps = new uint[] { 15999, 16000, 16001, 16002 };
                Random.Shared.Shuffle(steps);
                Steps = action == 15997 ? steps[..2] : steps;
                Performed = 0;
                DanceEnd = now + 15;
                return;
            }
            if (action is >= 15999 and <= 16002)
            {
                if (Dancing(now) && Performed < Steps.Length && Steps[Performed] == action) Performed++;
                return;
            }
            if (DancerFinishActions.Contains(action))
            {
                if (Performed > 0)
                {
                    if (Steps.Length == 2) { Set(1821, 60); Set(3867, 30); }
                    if (Steps.Length == 4) { Set(1822, 20); Set(2698, 30); Set(3869, 30); }
                }
                DanceEnd = now;
                return;
            }
            if (action is 15989 or 15990 or 15993 or 15994)
            {
                if (Random.Shared.Next(2) == 0) Set(action is 15989 or 15993 ? 2693u : 2694u, 30);
                if (Has(1821, now) || Has(1822, now)) GainEsprit(5);
            }
            else if (action is 15991 or 15992 or 15995 or 15996)
            {
                bool symmetry = action is 15991 or 15995;
                var normal = symmetry ? 2693u : 2694u;
                statuses.Remove(Has(normal, now) ? normal : symmetry ? 3017u : 3018u);
                if (Random.Shared.Next(2) == 0) Feathers = Math.Min(Feathers + 1, 4);
                if (Has(1821, now) || Has(1822, now)) GainEsprit(10);
            }
            else if (action is 16007 or 16008)
            {
                Feathers = Math.Max(0, Feathers - 1);
                if (Random.Shared.Next(2) == 0) Set(1820, 30);
            }
            else if (action is 16005 or 36985) { GainEsprit(-50); if (action == 36985) statuses.Remove(3869); }
            else if (action == 25790) { statuses.Remove(2698); GainEsprit(50); }
            else if (action == 36984) { statuses.Remove(3868); Set(1821, 60); Set(3867, 30); }
            else if (action == 16013) { Set(3017, 30); Set(3018, 30); Set(1820, 30); Set(2699, 30); Set(3868, 30); }
            else if (action == 16011) Set(2700, 20);
            else if (action == 16009) statuses.Remove(1820);
            else if (action == 25791) statuses.Remove(2699);
            else if (action == 25792) statuses.Remove(2700);
            else if (action == 36983) statuses.Remove(3867);
        }
    }

    private uint EffectiveActionBarSlotAction(ActionBarRenderedSlot slot) => (preferredActionBarJob, slot.Command.Type) switch
    {
        (38, 1) => dancerHud.Replace(slot.Command.Id, actionBarHudTime, danceStepRules),
        (25, 1) => blackMageHud.ResolveAction(slot.Command.Id),
        _ => slot.Command.Id
    };

    partial void OnActionBarCombatActionResolved(uint actionId, double now)
    {
        if (preferredActionBarJob == 38) dancerHud.Apply(actionId, now);
        else if (preferredActionBarJob == 25) blackMageHud.Apply(actionId, now);
        UpdateActionBarGaugePreview(now);
    }

    partial void CheckActionBarConditionalHighlight(uint actionId, uint statusId, double now, ref bool highlighted)
    {
        if (preferredActionBarJob == 38)
            highlighted |= dancerHud.Highlight(actionId, now) || (statusId != 0 && dancerHud.Has(statusId, now));
        else if (preferredActionBarJob == 25)
            highlighted |= actionId == 25797 && blackMageHud.Paradox || actionId == 36989 && blackMageHud.AstralSoul == 6 ||
                actionId is 7422 or 16507 && blackMageHud.Polyglot > 0 || actionId == 152 && blackMageHud.Firestarter;
    }

    partial void CheckActionBarGaugeTimers(double now, ref bool active)
    {
        if (preferredActionBarJob == 38) active |= dancerHud.HasTimers(now);
        else if (preferredActionBarJob == 25) active |= blackMageHud.HasTimers;
    }

    private void UpdateActionBarGaugePreview(double now)
    {
        actionBarHudTime = now;
        if (preferredActionBarJob == 25) blackMageHud.Update(now);
        foreach (var gauge in currentGaugeVisuals)
        {
            if (gauge.Name == "JobHudDNC0") DrawDancerSteps(gauge, now);
            else if (gauge.Name == "JobHudDNC1") DrawDancerFeathers(gauge);
            else DrawBlackMageGauge(gauge);
        }
    }

    private static readonly object GaugeReadout = new();
    private static TextBlock GaugeText(string value) => new()
    {
        Text = value, Foreground = Brushes.WhiteSmoke, FontSize = 16, FontWeight = FontWeights.SemiBold,
        TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
    };

    private static void RemoveGaugeReadout(Canvas canvas)
    {
        var previous = canvas.Children.OfType<FrameworkElement>().FirstOrDefault(element => ReferenceEquals(element.Tag, GaugeReadout));
        if (previous != null) canvas.Children.Remove(previous);
    }
}
