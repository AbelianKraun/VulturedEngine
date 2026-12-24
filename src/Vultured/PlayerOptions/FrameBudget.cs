namespace Vultured;

/// <summary>What one frame cost, in seconds.</summary>
/// <param name="Interval">From one frame to the next, which waits for the display and a frame-rate cap.</param>
/// <param name="Processor">Work of the game on the main thread.</param>
/// <param name="Graphics">Work of the graphics card, or null where nobody can tell, as in a browser.</param>
internal readonly record struct FrameCost(float Interval, float Processor, float? Graphics);

/// <summary>
/// Decides when automatic quality steps down and up, from frame costs alone. It lowers the resolution in steps, then the
/// tier, and goes back the same way. Three things keep it from swinging: the gap between the load that steps down and the
/// one that allows a step up, what each step was measured to save, and a wait before a level that did not hold, which
/// doubles each time.
/// </summary>
internal sealed class FrameBudget
{
    /// <summary>Resolution steps below the tier's own, each a tenth of it.</summary>
    internal const int ScaleSteps = 3;
    private const float Window = 0.5f, SettleTime = 0.5f, LoadingSettleTime = 2, Trial = 4, FirstWait = 10, LongestWait = 160;
    /// <summary>Shares of the budget: above the first it steps down, and a step up must be expected to stay below the second.</summary>
    private const float TooSlow = 1.05f, Roomy = 0.9f;
    /// <summary>What a tier is taken to cost over the next lower one before it was measured.</summary>
    private const float UnknownTierCost = 1.4f;
    private const int SlowWindows = 2, RoomyWindows = 4;
    /// <summary>A frame longer than this is a stall, unless this many come in a row.</summary>
    private const float Stall = 0.25f;
    private const int StallsInARow = 3;

    internal readonly record struct Level(int Tier, int Step)
    {
        internal float Scale => 1 - 0.1f * Step;
    }

    private readonly Dictionary<int, float> _tierCosts = [];
    /// <summary>How often each level was too slow after a step up to it.</summary>
    private readonly Dictionary<Level, int> _failures = [];
    private float _time, _load, _processor, _settle, _sinceChange, _loadBefore;
    private int _frames, _slow, _roomy;
    /// <summary>The level before the last step up, or null after a step down.</summary>
    private Level? _below;
    private int _droppedTier = -1, _stalls;
    /// <summary>Whether a step down since the top, or since the scene loaded, made frames faster.</summary>
    private bool _helped;
    /// <summary>The load that no simpler picture lowered, or 0. While it lasts the picture stays as it is.</summary>
    private float _hopeless;

    public Level Current { get; private set; }

    /// <summary>Starts over from the tier the player chose.</summary>
    public void Reset(int tier)
    {
        Current = new(tier, 0);
        _tierCosts.Clear();
        _failures.Clear();
        (_below, _droppedTier, _loadBefore, _hopeless, _helped) = (null, -1, 0, 0, false);
        Settle(SettleTime);
    }

    /// <summary>Forgets the frames so far, which do not count, such as those of a loading scene.</summary>
    public void Hold()
    {
        // The scene that comes may be slow for other reasons than the one that goes.
        (_droppedTier, _loadBefore, _hopeless, _helped) = (-1, 0, 0, false);
        Settle(LoadingSettleTime);
    }

    /// <summary>Takes a frame. Returns why <see cref="Current"/> changed, or null when it did not.</summary>
    /// <param name="highest">The tier the player chose, which it never exceeds.</param>
    public string? Add(in FrameCost cost, float budget, int highest)
    {
        if (!(cost.Interval > 0)) return null;
        // A stall, such as a window being dragged, says nothing about the picture. One after the other is a slow game.
        _stalls = cost.Interval > Stall ? _stalls + 1 : 0;
        if (_stalls is > 0 and < StallsInARow) return null;
        var interval = MathF.Min(cost.Interval, Stall);
        _sinceChange += interval;
        if (_settle > 0)
        {
            _settle -= interval;
            return null;
        }
        _time += interval;
        _frames++;
        _load += cost.Graphics ?? interval;
        _processor += cost.Processor;
        if (_time < Window) return null;
        var (load, processor) = (_load / _frames, _processor / _frames);
        ClearWindow();
        if (_hopeless > 0)
        {
            if (load > _hopeless * 0.8f && load < _hopeless * 1.25f) return null;
            _hopeless = 0;
        }

        if (_loadBefore > 0)
        {
            _helped |= load < _loadBefore * 0.95f;
            if (_droppedTier >= 0) _tierCosts[_droppedTier] = Math.Clamp(_loadBefore / load, 1.05f, 8);
            (_droppedTier, _loadBefore) = (-1, 0);
        }

        if (load > budget * TooSlow)
        {
            _roomy = 0;
            // Where only the interval is known, a processor that fills the frame would not get faster with a simpler picture.
            if (cost.Graphics is null && processor > budget * Roomy) return null;
            return ++_slow >= SlowWindows ? StepDown(load, budget, highest) : null;
        }
        _slow = 0;
        if (Next(highest) is not { } next) return null;

        // Without the graphics card's own time, the display's rate hides how much room there is. Then only trying tells.
        var hidden = cost.Graphics is null && load > budget * Roomy * 0.9f;
        var room = load * Cost(next) <= budget * Roomy;
        _roomy = room || hidden ? _roomy + 1 : 0;
        var failures = _failures.GetValueOrDefault(next);
        var wait = failures > 0 ? MathF.Min(FirstWait * MathF.Pow(2, failures - 1), LongestWait) : room ? 0 : FirstWait;
        return _roomy >= RoomyWindows && _sinceChange >= wait ? StepUp(next, load, budget) : null;
    }

    private Level? Next(int highest) => Current.Step > 0 ? Current with { Step = Current.Step - 1 }
        : Current.Tier < highest ? Current with { Tier = Current.Tier + 1 } : null;

    /// <summary>How many times as much <paramref name="next"/> may cost: at most the pixels it adds, or what the tier was seen to save.</summary>
    private float Cost(Level next)
    {
        if (next.Tier != Current.Tier) return _tierCosts.GetValueOrDefault(next.Tier, UnknownTierCost);
        var sides = next.Scale / Current.Scale;
        return sides * sides;
    }

    private string? StepDown(float load, float budget, int highest)
    {
        if (Current == new Level(highest, 0)) _helped = false;
        if (_below is { } below)
        {
            _below = null;
            _failures[Current] = _failures.GetValueOrDefault(Current) + 1;
            if (_sinceChange <= Trial)
            {
                Change(below);
                return Reason("back again", load, budget);
            }
        }
        if (Current.Step < ScaleSteps)
        {
            _loadBefore = load;
            Change(Current with { Step = Current.Step + 1 });
        }
        else if (Current.Tier > 0)
        {
            (_droppedTier, _loadBefore) = (Current.Tier, load);
            Change(Current with { Tier = Current.Tier - 1 });
        }
        else if (!_helped)
        {
            // Something else is slow, such as a display with a lower rate than the target. The player keeps the good picture.
            _hopeless = load;
            Change(new(highest, 0));
            return Reason("a simpler picture does not help", load, budget);
        }
        else return null;
        return Reason("over the budget", load, budget);
    }

    private string StepUp(Level next, float load, float budget)
    {
        _below = Current;
        Change(next);
        return Reason("room to spare", load, budget);
    }

    private static string Reason(string why, float load, float budget) =>
        FormattableString.Invariant($"{why}: {load * 1000:0.0} ms of {budget * 1000:0.0} ms");

    private void Change(Level level)
    {
        Current = level;
        _sinceChange = 0;
        Settle(SettleTime);
    }

    private void Settle(float seconds)
    {
        _settle = MathF.Max(_settle, seconds);
        (_slow, _roomy) = (0, 0);
        ClearWindow();
    }

    private void ClearWindow() => (_time, _load, _processor, _frames) = (0, 0, 0, 0);
}
