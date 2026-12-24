namespace Vultured;

/// <summary>A change from what the weather was at one moment to a profile. <see cref="Step"/> moves it on.</summary>
internal readonly record struct WeatherBlend
{
    private readonly WeatherState _from;
    private readonly (WeatherProfile Profile, float Weight)[] _fromMix;
    private readonly double _elapsed;

    public WeatherBlend(WeatherProfile profile) => (Target, _fromMix) = (profile, []);

    private WeatherBlend(in WeatherBlend from, WeatherProfile target, double duration) =>
        (Target, Duration, _from, _fromMix) = (target, duration, from.State, duration > 0 ? from.Shares() : []);

    public WeatherProfile Target { get; private init; }
    public double Duration { get; }
    public double Remaining => Math.Max(0, Duration - _elapsed);

    /// <summary>How much of the change is done, from 0 to 1, slow at both ends.</summary>
    public float Progress
    {
        get
        {
            if (_elapsed >= Duration) return 1;
            var t = (float)(_elapsed / Duration);
            return t * t * (3 - 2 * t);
        }
    }

    public WeatherState State => _elapsed >= Duration ? Target.State : WeatherState.Blend(_from, Target.State, Progress);

    /// <summary>
    /// The profiles that show and their shares, which add up to about 1. A script that changes its mind every frame adds to
    /// the shares there are, and what no one would hear is left out.
    /// </summary>
    private (WeatherProfile Profile, float Weight)[] Shares()
    {
        const float least = 0.001f;
        const int most = 16;
        var progress = Progress;
        return [.. _fromMix.Select(part => (part.Profile, Weight: part.Weight * (1 - progress))).Append((Profile: Target, Weight: progress))
            .GroupBy(part => part.Profile, (profile, parts) => (Profile: profile, Weight: parts.Sum(part => part.Weight)))
            .Where(part => part.Weight >= least).OrderByDescending(part => part.Weight).Take(most)];
    }

    /// <summary>Adds the sounds of the profiles that show, each with its part of <paramref name="share"/>.</summary>
    public void Sounds(float share, List<(WeatherSound Sound, float Share)> found)
    {
        if (share <= 0) return;
        var progress = Progress;
        if (progress < 1)
            foreach (var (profile, weight) in _fromMix) Add(profile, share * weight * (1 - progress), found);
        if (progress > 0) Add(Target, share * progress, found);

        static void Add(WeatherProfile profile, float part, List<(WeatherSound, float)> found)
        {
            foreach (var sound in profile.Sounds) found.Add((sound, part));
        }
    }

    public WeatherBlend To(WeatherProfile target, double seconds) => new(in this, target, seconds > 0 && double.IsFinite(seconds) ? seconds : 0);

    /// <summary>The same change with other values for its goal, when someone edits the profile.</summary>
    public WeatherBlend Toward(WeatherProfile target) => this with { Target = target };

    public WeatherBlend Step(double seconds) => new(in this, seconds);

    private WeatherBlend(in WeatherBlend from, double seconds)
    {
        this = from;
        _elapsed = Math.Min(from.Duration, from._elapsed + seconds);
    }
}

/// <summary>
/// What the weather of a scene does over time: the change that runs, what is queued and the schedule. It goes from one
/// change to the next at their exact times, so a copy run ahead tells the future whatever the frame rate is.
/// </summary>
internal sealed class WeatherTimeline(WeatherProfile profile, int seed, Func<string, WeatherProfile?> find)
{
    /// <summary>Hours a scheduled day entry may start early, so that the rounding of the clock cannot flip it back.</summary>
    private const double HourTolerance = 1e-3;

    private readonly List<(WeatherProfile Profile, double After, double Transition)> _queue = [];
    private double _queueWait, _slotWait;
    private int _entry = -1, _step;
    private double _at;

    public WeatherBlend Blend { get; private set; } = new(profile);
    public WeatherSchedule? Schedule { get; private set; }

    /// <summary>Whether a script set the weather and the schedule waits for <see cref="Resume"/>.</summary>
    public bool Overridden { get; private set; }

    public IEnumerable<string> Queued => _queue.Select(item => item.Profile.Key);

    /// <summary>Hears of each change as it starts, with the seconds into the step at which it does.</summary>
    public Action<WeatherChange, double>? Changing { get; init; }

    public WeatherTimeline Copy(Action<WeatherChange, double>? changing)
    {
        var copy = new WeatherTimeline(Blend.Target, seed, find)
        {
            Blend = Blend, Schedule = Schedule, Overridden = Overridden, Changing = changing,
            _queueWait = _queueWait, _slotWait = _slotWait, _entry = _entry, _step = _step,
        };
        copy._queue.AddRange(_queue);
        return copy;
    }

    public void SetProfile(WeatherProfile target, double seconds)
    {
        _queue.Clear();
        Overridden = Schedule is not null;
        Start(target, seconds, scheduled: false);
    }

    public void Queue(WeatherProfile target, double after, double transition)
    {
        if (_queue.Count == 0) _queueWait = Blend.Remaining + after;
        _queue.Add((target, after, transition));
    }

    public void ClearQueue() => _queue.Clear();

    public void Retarget(WeatherProfile target) => Blend = Blend.Toward(target);

    /// <summary>Follows another schedule from its start, or none. The weather that shows stays until the first step.</summary>
    public void Follow(WeatherSchedule? schedule)
    {
        (Schedule, Overridden, _entry, _step, _slotWait) = (schedule, false, -1, 0, 0);
    }

    /// <summary>Goes back to what the schedule says now.</summary>
    public void Resume(double? seconds)
    {
        if (Schedule is null || !Overridden) return;
        Overridden = false;
        _queue.Clear();
        if (_entry >= 0) Show(seconds);
    }

    /// <param name="hour">Hour of the day at the start of the step.</param>
    /// <param name="hoursPerSecond">Speed of the day, 0 for one that stands still.</param>
    /// <param name="instant">Whether the first weather of a schedule is there at once: the scene starts with it.</param>
    public void Advance(double seconds, double hour, double hoursPerSecond, bool instant = false)
    {
        _at = 0;
        if (Schedule is { Mode: WeatherScheduleMode.Day } day)
        {
            var now = day.EntryAt(Wrap(hour + HourTolerance));
            if (now != _entry)
            {
                _entry = now;
                if (!Overridden) Show(instant ? 0 : null);
            }
        }
        else if (Schedule is not null && _entry < 0)
        {
            NextSlot();
            if (!Overridden) Show(instant ? 0 : null);
        }

        while (true)
        {
            var next = -1;
            var slot = Schedule switch
            {
                null => double.PositiveInfinity,
                { Mode: WeatherScheduleMode.Day } => hoursPerSecond > 0 ? Schedule.HoursToNext(hour, _entry, out next) / hoursPerSecond : double.PositiveInfinity,
                _ => _slotWait,
            };
            var queued = _queue.Count > 0 ? _queueWait : double.PositiveInfinity;
            var wait = Math.Min(slot, queued);
            if (wait > seconds) break;
            Step(wait);
            seconds -= wait;
            _at += wait;
            hour = Wrap(hour + hoursPerSecond * wait);
            if (slot <= queued)
            {
                if (next >= 0) (hour, _entry) = (Schedule!.Entries[next].Hour, next);
                else NextSlot();
                if (!Overridden) Show(null);
            }
            else
            {
                var (target, _, transition) = _queue[0];
                _queue.RemoveAt(0);
                Overridden = Schedule is not null;
                Start(target, transition, scheduled: false);
                if (_queue.Count > 0) _queueWait = Blend.Remaining + _queue[0].After;
            }
        }
        Step(seconds);
        _at = 0;
    }

    private void Step(double seconds)
    {
        Blend = Blend.Step(seconds);
        _queueWait -= seconds;
        _slotWait -= seconds;
    }

    private void NextSlot() => (_entry, _slotWait) = Schedule!.Next(_entry, seed, _step++);

    private void Show(double? seconds)
    {
        var entry = Schedule!.Entries[_entry];
        // A name that means nothing leaves the weather as it is.
        if (find(entry.Profile) is { } target && !ReferenceEquals(target, Blend.Target)) Start(target, seconds ?? entry.TransitionSeconds, scheduled: true);
    }

    private void Start(WeatherProfile target, double seconds, bool scheduled)
    {
        var from = Blend.Target.Key;
        var next = Blend.To(target, seconds);
        // Whoever hears of it can still see whether the change before had arrived.
        Changing?.Invoke(new(from, target.Key, (float)next.Duration, scheduled) { Target = target }, _at);
        Blend = next;
    }

    private static double Wrap(double hour) => hour >= 24 ? hour % 24 : hour < 0 ? hour % 24 + 24 : hour;
}
