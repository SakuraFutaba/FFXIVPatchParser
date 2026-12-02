namespace FFXIVPatchParser.Desktop;

/// <summary>国服 7.58、100 级 PvE 黑魔量谱的离线状态。</summary>
internal sealed class BlackMageHudState
{
    private const int MaxElementStacks = 3;
    private const int MaxUmbralHearts = 3;
    private const int MaxPolyglot = 3;
    private const int MaxAstralSoul = 6;
    private const double PolyglotInterval = 30;

    private const uint Fire = 141, Blizzard = 142, BlizzardII = 25793, FireII = 147;
    private const uint Transpose = 149, FireIII = 152, BlizzardIII = 154, Manafont = 158;
    private const uint Freeze = 159, Flare = 162, BlizzardIV = 3576, FireIV = 3577, Foul = 7422;
    private const uint Despair = 16505, UmbralSoul = 16506, Xenoglossy = 16507;
    private const uint HighFireII = 25794, HighBlizzardII = 25795, Amplifier = 25796;
    private const uint ParadoxAction = 25797, FlareStar = 36989;

    private double? nextPolyglot;
    private double lastUpdate;

    internal int ElementStacks { get; private set; }
    internal int UmbralHearts { get; private set; }
    internal int Polyglot { get; private set; }
    internal int AstralSoul { get; private set; }
    internal bool Paradox { get; private set; }
    internal bool Firestarter { get; private set; }
    internal bool HasTimers => nextPolyglot.HasValue;
    internal double PolyglotProgress => nextPolyglot is double next
        ? Math.Clamp(1 - (next - lastUpdate) / PolyglotInterval, 0, 1)
        : 0;

    internal void Reset()
    {
        ElementStacks = UmbralHearts = Polyglot = AstralSoul = 0;
        Paradox = Firestarter = false;
        nextPolyglot = null;
        lastUpdate = 0;
    }

    internal bool Update(double now)
    {
        if (!double.IsFinite(now) || now <= lastUpdate) return false;
        lastUpdate = now;
        if (nextPolyglot is not double next) return false;

        if (now >= next)
        {
            var elapsed = Math.Floor((now - next) / PolyglotInterval) + 1;
            Polyglot = (int)Math.Min(MaxPolyglot, Polyglot + elapsed);
            nextPolyglot = next + elapsed * PolyglotInterval;
        }

        return true;
    }

    internal uint ResolveAction(uint actionId) => Paradox && actionId is Fire or Blizzard ? ParadoxAction : actionId;

    internal bool CanUse(uint actionId) => actionId switch
    {
        Transpose or Amplifier => ElementStacks != 0,
        Manafont or Flare or FireIV or Despair => ElementStacks > 0,
        Freeze or BlizzardIV or UmbralSoul => ElementStacks < 0,
        Foul or Xenoglossy => Polyglot > 0,
        FlareStar => AstralSoul == MaxAstralSoul,
        ParadoxAction => Paradox,
        _ => true,
    };

    internal bool Apply(uint actionId, double now)
    {
        Update(now);
        if (!CanUse(actionId)) return false;

        switch (actionId)
        {
            case Fire:
                SpendHeartInFire();
                SetElement(ElementStacks < 0 ? 0 : Math.Min(MaxElementStacks, ElementStacks + 1));
                break;
            case Blizzard:
                SetElement(ElementStacks > 0 ? 0 : Math.Max(-MaxElementStacks, ElementStacks - 1));
                break;
            case FireIII:
                if (!Firestarter) SpendHeartInFire();
                Firestarter = false;
                SetElement(MaxElementStacks);
                break;
            case FireII:
            case HighFireII:
                SpendHeartInFire();
                SetElement(MaxElementStacks);
                break;
            case BlizzardII:
            case BlizzardIII:
            case HighBlizzardII:
                SetElement(-MaxElementStacks);
                break;
            case Transpose:
                SetElement(-Math.Sign(ElementStacks));
                break;
            case Manafont:
                SetElement(MaxElementStacks);
                UmbralHearts = MaxUmbralHearts;
                Paradox = true;
                break;
            case Freeze:
            case BlizzardIV:
                UmbralHearts = MaxUmbralHearts;
                break;
            case UmbralSoul:
                SetElement(Math.Max(-MaxElementStacks, ElementStacks - 1));
                UmbralHearts = Math.Min(MaxUmbralHearts, UmbralHearts + 1);
                break;
            case FireIV:
                SpendHeartInFire();
                AstralSoul = Math.Min(MaxAstralSoul, AstralSoul + 1);
                break;
            case Flare:
                SetElement(MaxElementStacks);
                UmbralHearts = 0;
                AstralSoul = Math.Min(MaxAstralSoul, AstralSoul + 3);
                break;
            case Despair:
                SetElement(MaxElementStacks);
                break;
            case FlareStar:
                AstralSoul = 0;
                break;
            case Amplifier:
                Polyglot = Math.Min(MaxPolyglot, Polyglot + 1);
                break;
            case Foul:
            case Xenoglossy:
                Polyglot--;
                break;
            case ParadoxAction:
                Paradox = false;
                if (ElementStacks > 0) Firestarter = true;
                break;
            default:
                return false;
        }

        return true;
    }

    private void SpendHeartInFire()
    {
        if (ElementStacks > 0 && UmbralHearts > 0) UmbralHearts--;
    }

    private void SetElement(int value)
    {
        if (value == 0)
        {
            UmbralHearts = AstralSoul = 0;
            Paradox = false;
            nextPolyglot = null;
        }
        else
        {
            if (ElementStacks == 0) nextPolyglot = lastUpdate + PolyglotInterval;
            if ((ElementStacks == MaxElementStacks && value < 0) ||
                (ElementStacks == -MaxElementStacks && value > 0 && UmbralHearts == MaxUmbralHearts))
                Paradox = true;
            if (value < 0) AstralSoul = 0;
        }

        ElementStacks = value;
    }
}
