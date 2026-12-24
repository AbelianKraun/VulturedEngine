using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>How a <see cref="WeatherSchedule"/> picks the next weather.</summary>
public enum WeatherScheduleMode
{
    /// <summary>The entries one after the other.</summary>
    Sequence,
    /// <summary>Any entry, the likelier the higher its weight, but never the same twice in a row. The seed of the weather decides which.</summary>
    Random,
    /// <summary>The entry whose hour the <see cref="TimeOfDay"/> of the scene passed last.</summary>
    Day,
}

/// <summary>One weather of a <see cref="WeatherSchedule"/>.</summary>
public sealed record WeatherScheduleEntry
{
    /// <summary>The asset key, registered name or preset name of a <see cref="WeatherProfile"/>.</summary>
    public string Profile { get; init; } = nameof(WeatherPreset.Clear);
    /// <summary>The shortest time in seconds until the next weather starts. For sequences and random tables.</summary>
    public float MinSeconds { get; init; } = 60;
    /// <summary>The longest time in seconds until the next weather starts.</summary>
    public float MaxSeconds { get; init; } = 60;
    /// <summary>Chance in a random table, relative to the other entries.</summary>
    public float Weight { get; init; } = 1;
    /// <summary>Hour of the day at which the weather starts, for schedules over the day.</summary>
    public float Hour { get; init; }
    /// <summary>Seconds the change into this weather takes.</summary>
    public float TransitionSeconds { get; init; } = 10;
}

/// <summary>
/// What the weather does over time, in <see cref="WeatherSystem.Schedule"/>. The same seed gives the same weather, so
/// <see cref="WeatherSystem.Forecast"/> can tell it ahead.
/// </summary>
public sealed record WeatherSchedule
{
    public WeatherScheduleMode Mode { get; init; }
    public WeatherScheduleEntry[] Entries { get; init; } = [];
    /// <summary>Whether a sequence starts again after its last entry, or stays there.</summary>
    public bool Loop { get; init; } = true;

    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public void Validate()
    {
        if (!Enum.IsDefined(Mode)) throw new ArgumentException("Choose a valid schedule mode.");
        if (Entries is not { Length: > 0 }) throw new ArgumentException("A weather schedule needs an entry.");
        foreach (var entry in Entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Profile)) throw new ArgumentException("Every schedule entry needs a weather profile.");
            if (!(entry.MinSeconds >= 0.1f) || !(entry.MaxSeconds >= entry.MinSeconds) || !float.IsFinite(entry.MaxSeconds))
                throw new ArgumentException("The time of a schedule entry goes from 0.1 seconds up, the lower value first.");
            if (!(entry.Weight >= 0) || !float.IsFinite(entry.Weight)) throw new ArgumentException("The weight of a schedule entry cannot be negative.");
            if (!(entry.Hour is >= 0 and < 24)) throw new ArgumentException("The hour of a schedule entry goes from 0 to 24.");
            if (!(entry.TransitionSeconds >= 0) || !float.IsFinite(entry.TransitionSeconds)) throw new ArgumentException("The transition of a schedule entry cannot be negative.");
        }
        if (Mode == WeatherScheduleMode.Random && Entries.All(entry => entry.Weight == 0)) throw new ArgumentException("A random table needs an entry with a weight.");
    }

    // Arrays compare by reference, and an unchanged schedule must not look like an edit.
    public bool Equals(WeatherSchedule? other) => other is not null && Mode == other.Mode && Loop == other.Loop && Entries.AsSpan().SequenceEqual(other.Entries);
    public override int GetHashCode() => HashCode.Combine(Mode, Loop, Entries.Length);

    /// <summary>The entry at an hour of a day: the last one that started, which before the first of the day is yesterday's last.</summary>
    internal int EntryAt(double hour)
    {
        int found = -1, last = 0;
        for (var index = 0; index < Entries.Length; index++)
        {
            if (Entries[index].Hour > Entries[last].Hour) last = index;
            if (Entries[index].Hour <= hour && (found < 0 || Entries[index].Hour >= Entries[found].Hour)) found = index;
        }
        return found < 0 ? last : found;
    }

    /// <summary>Hours from <paramref name="hour"/> until an entry other than <paramref name="current"/> starts, or infinity.</summary>
    internal double HoursToNext(double hour, int current, out int next)
    {
        var wait = double.PositiveInfinity;
        next = current;
        for (var index = 0; index < Entries.Length; index++)
        {
            if (Entries[index].Hour == Entries[current].Hour) continue;
            var hours = Entries[index].Hour - hour;
            if (hours < 0) hours += 24;
            if (hours > wait || hours == wait && index < next) continue;
            (wait, next) = (hours, index);
        }
        return wait;
    }

    /// <summary>The entry after <paramref name="previous"/> (-1 at the start) and how long it lasts, for the <paramref name="step"/>th change.</summary>
    internal (int Entry, double Seconds) Next(int previous, int seed, int step)
    {
        var entry = 0;
        if (Mode == WeatherScheduleMode.Sequence)
        {
            entry = previous + 1;
            if (entry >= Entries.Length) entry = Loop ? 0 : Entries.Length - 1;
        }
        else
        {
            var total = 0.0;
            for (var index = 0; index < Entries.Length; index++) total += Chance(index);
            if (total == 0) entry = previous;
            else
            {
                var pick = Share(seed, step * 2) * total;
                for (var index = 0; index < Entries.Length; index++)
                {
                    if (Chance(index) == 0) continue;
                    entry = index;
                    pick -= Chance(index);
                    if (pick < 0) break;
                }
            }
        }
        var ends = Mode == WeatherScheduleMode.Sequence && !Loop && entry == Entries.Length - 1;
        return (entry, ends ? double.PositiveInfinity : double.Lerp(Entries[entry].MinSeconds, Entries[entry].MaxSeconds, Share(seed, step * 2 + 1)));

        double Chance(int index) => index == previous ? 0 : Entries[index].Weight;
    }

    /// <summary>A number from 0 to 1 that depends only on the seed and its place (SplitMix64).</summary>
    private static double Share(int seed, int place)
    {
        var value = unchecked(((ulong)(uint)seed << 32 | (uint)place) + 0x9E3779B97F4A7C15UL);
        value = unchecked((value ^ value >> 30) * 0xBF58476D1CE4E5B9UL);
        value = unchecked((value ^ value >> 27) * 0x94D049BB133111EBUL);
        return ((value ^ value >> 31) >> 11) * (1.0 / (1UL << 53));
    }
}

/// <summary>The weather at one moment ahead, from <see cref="WeatherSystem.Forecast"/> and <see cref="WeatherSystem.Upcoming"/>.</summary>
/// <param name="Profile">The key of the weather that shows or comes in then.</param>
/// <param name="StartsIn">Seconds until the change into it starts, negative for one that already did.</param>
/// <param name="TransitionSeconds">Seconds that change takes.</param>
/// <param name="State">The values then: part of the way while the change is running.</param>
public readonly record struct WeatherForecast(string Profile, float StartsIn, float TransitionSeconds, WeatherState State);

/// <summary>A change of the weather, for <see cref="WeatherSystem.Changing"/> and <see cref="WeatherSystem.Changed"/>.</summary>
/// <param name="From">The key of the weather before.</param>
/// <param name="To">The key of the weather that comes.</param>
/// <param name="TransitionSeconds">Seconds the change takes.</param>
/// <param name="Scheduled">Whether the <see cref="WeatherSystem.Schedule"/> asked for it, not a script.</param>
public readonly record struct WeatherChange(string From, string To, float TransitionSeconds, bool Scheduled)
{
    /// <summary>The profile that comes.</summary>
    public required WeatherProfile Target { get; init; }
}
