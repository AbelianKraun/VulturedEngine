namespace Vultured.Editor;

/// <summary>Changes to the project's audio mixer that touch more than one of its entries.</summary>
internal static class MixerEditing
{
    /// <summary>The buses as the tree shows them, each after its parent, with their depth.</summary>
    public static IEnumerable<(AudioBusSettings Bus, int Depth)> Tree(AudioMixerSettings mixer)
    {
        return Under(null, 0);

        IEnumerable<(AudioBusSettings, int)> Under(string? parent, int depth) => mixer.Buses.Where(bus => bus.Parent == parent)
            .SelectMany(bus => Under(bus.Name, depth + 1).Prepend((bus, depth)));
    }

    public static AudioMixerSettings Change(AudioMixerSettings mixer, string name, Func<AudioBusSettings, AudioBusSettings> change) =>
        mixer with { Buses = [.. mixer.Buses.Select(bus => bus.Name == name ? change(bus) : bus)] };

    public static AudioMixerSettings Add(AudioMixerSettings mixer, string parent, out string name)
    {
        name = Free("New bus", mixer.Buses.Select(bus => bus.Name));
        return mixer with { Buses = [.. mixer.Buses, new() { Name = name, Parent = parent }] };
    }

    /// <summary>Removes a bus: its children play into its parent, and nothing names it any more.</summary>
    public static AudioMixerSettings Remove(AudioMixerSettings mixer, string name)
    {
        if (name == AudioMixer.MasterBus) throw new ArgumentException($"The '{AudioMixer.MasterBus}' bus cannot be removed.");
        var parent = mixer.Buses.Single(bus => bus.Name == name).Parent;
        return mixer with
        {
            Buses = [.. mixer.Buses.Where(bus => bus.Name != name).Select(bus => bus with
            {
                Parent = bus.Parent == name ? parent : bus.Parent, Ducking = [.. bus.Ducking.Where(duck => duck.By != name)],
            })],
            Snapshots = [.. mixer.Snapshots.Select(snapshot => snapshot with
            {
                Buses = snapshot.Buses.Where(entry => entry.Key != name).ToDictionary(),
            })],
        };
    }

    /// <summary>Renames a bus wherever the mixer names it. Audio sources in scenes keep the name they have.</summary>
    public static AudioMixerSettings Rename(AudioMixerSettings mixer, string name, string to)
    {
        if (name == AudioMixer.MasterBus) throw new ArgumentException($"The '{AudioMixer.MasterBus}' bus keeps its name.");
        string? New(string? bus) => bus == name ? to : bus;
        var renamed = mixer with
        {
            Buses = [.. mixer.Buses.Select(bus => bus with
            {
                Name = New(bus.Name)!, Parent = New(bus.Parent), Ducking = [.. bus.Ducking.Select(duck => duck with { By = New(duck.By)! })],
            })],
        };
        renamed.Validate(); // Before the snapshots, whose keys must be unique.
        return renamed with
        {
            Snapshots = [.. mixer.Snapshots.Select(snapshot => snapshot with { Buses = snapshot.Buses.ToDictionary(entry => New(entry.Key)!, entry => entry.Value) })],
        };
    }

    public static AudioMixerSettings AddSnapshot(AudioMixerSettings mixer, out string name)
    {
        name = Free("New snapshot", mixer.Snapshots.Select(snapshot => snapshot.Name));
        return mixer with { Snapshots = [.. mixer.Snapshots, new() { Name = name }] };
    }

    public static AudioMixerSettings ChangeSnapshot(AudioMixerSettings mixer, string name, Func<AudioSnapshotSettings, AudioSnapshotSettings?> change) =>
        mixer with { Snapshots = [.. mixer.Snapshots.Select(snapshot => snapshot.Name == name ? change(snapshot) : snapshot).OfType<AudioSnapshotSettings>()] };

    /// <summary>What a snapshot does to a bus; null leaves the bus alone.</summary>
    public static AudioMixerSettings ChangeState(AudioMixerSettings mixer, string snapshot, string bus, AudioBusState? state) =>
        ChangeSnapshot(mixer, snapshot, item =>
        {
            var buses = item.Buses.Where(entry => entry.Key != bus).ToDictionary();
            if (state is not null) buses[bus] = state;
            return item with { Buses = buses };
        });

    private static string Free(string name, IEnumerable<string> taken)
    {
        var names = taken.ToHashSet(StringComparer.Ordinal);
        return names.Contains(name) ? Enumerable.Range(2, int.MaxValue - 2).Select(number => $"{name} {number}").First(candidate => !names.Contains(candidate)) : name;
    }
}
