namespace Vultured;

/// <summary>
/// The buses every sound goes through, as <c>App.Mixer</c>: a tree that ends in <see cref="Master"/>. The scenes of the
/// running game share it, and it starts with the project's settings. Changes last until the game ends; only
/// <see cref="AudioBus.UserVolume"/> is kept with the player's settings. Use it on the frame thread.
/// </summary>
public sealed class AudioMixer
{
    public const string MasterBus = "Master";
    public const string MusicBus = "Music";
    public const string SfxBus = "SFX";
    public const string VoiceBus = "Voice";
    public const string UiBus = "UI";

    /// <summary>
    /// The snapshot that comes on top of the one in effect while the listener is in water with
    /// <see cref="UnderwaterSettings.MuffleSound"/>. A mixer without one of this name uses <see cref="Muffled"/>.
    /// </summary>
    public const string UnderwaterSnapshot = "Underwater";

    /// <summary>Under water without a snapshot for it: the world and the voices sound dull, the music less so, the interface as ever.</summary>
    internal static readonly AudioSnapshotSettings Muffled = new()
    {
        Name = UnderwaterSnapshot,
        Buses = new()
        {
            [SfxBus] = new() { Volume = 0.85f, LowPass = 650 },
            [VoiceBus] = new() { Volume = 0.85f, LowPass = 800 },
            [MusicBus] = new() { Volume = 0.8f, LowPass = 1600 },
        },
    };

    private const float DiveSeconds = 0.25f;

    /// <summary>The section of the player's settings that holds the user volumes.</summary>
    internal const string SettingsSection = "vultured.audio";

    // Children before parents, so one pass over it sums the tree.
    private AudioBus[] _order = [];
    private readonly List<AudioBus> _buses = [];
    private readonly Dictionary<string, AudioBus> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AudioSnapshotSettings> _snapshots = new(StringComparer.Ordinal);
    private Func<SaveSection>? _settings;
    private float _elapsed, _duration;
    private Dictionary<string, AudioBusState> _from = [];
    private float _submerged;

    internal AudioMixer() => Settings = new();

    /// <summary>Held while the buses change and while the desktop mixes a block, which happens on another thread.</summary>
    internal object Sync { get; } = new();

    /// <summary>The bus that everything ends in.</summary>
    public AudioBus Master => _byName[MasterBus];

    /// <summary>Every bus, in the order of the settings.</summary>
    public IReadOnlyList<AudioBus> Buses => _buses;

    internal ReadOnlySpan<AudioBus> ChildrenFirst => _order;

    internal bool AnySolo { get; private set; }

    /// <exception cref="KeyNotFoundException">There is no such bus.</exception>
    public AudioBus this[string name] => Find(name) ?? throw new KeyNotFoundException($"The mixer has no bus '{name}'.");

    public AudioBus? Find(string name) => _byName.GetValueOrDefault(name);

    /// <summary>The bus a sound that asks for <paramref name="name"/> plays on: that one, or the master when there is none.</summary>
    internal AudioBus Route(string name) => _byName.TryGetValue(name, out var bus) ? bus : Master;

    /// <summary>
    /// The buses and snapshots as settings. Assigning replaces them all; buses that keep their name keep their sounds, solo
    /// and user volume, and the snapshot in effect stays when there is still one of that name.
    /// </summary>
    public AudioMixerSettings Settings
    {
        get => new() { Buses = [.. _buses.Select(bus => bus.Settings with { Ducking = [.. bus.Ducking.Where(duck => _byName.ContainsKey(duck.By))] })], Snapshots = [.. _snapshots.Values] };
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            lock (Sync)
            {
                var previous = _buses.ToDictionary(bus => bus.Name, StringComparer.Ordinal);
                _buses.Clear();
                _byName.Clear();
                foreach (var settings in value.Buses)
                {
                    var bus = previous.GetValueOrDefault(settings.Name) ?? Create(settings.Name);
                    bus.Apply(settings);
                    _buses.Add(bus);
                    _byName.Add(bus.Name, bus);
                }
                foreach (var settings in value.Buses) _byName[settings.Name].Attach(settings.Parent is { } parent ? _byName[parent] : null);
                _snapshots.Clear();
                foreach (var snapshot in value.Snapshots) _snapshots.Add(snapshot.Name, snapshot);
                if (Snapshot is { } current && !_snapshots.ContainsKey(current)) EndSnapshot();
                Reorder();
            }
        }
    }

    /// <summary>Adds a bus that plays into <paramref name="parent"/>, or into the master.</summary>
    /// <exception cref="ArgumentException">The name is taken or not usable.</exception>
    public AudioBus Add(string name, string? parent = null)
    {
        AudioMixerSettings.CheckName(name, "bus");
        if (_byName.ContainsKey(name)) throw new ArgumentException($"The mixer already has a bus '{name}'.", nameof(name));
        if (_buses.Count == AudioMixerSettings.MaxBuses) throw new InvalidOperationException($"A mixer has at most {AudioMixerSettings.MaxBuses} buses.");
        var above = parent is null ? Master : this[parent];
        var bus = Create(name);
        lock (Sync)
        {
            bus.Attach(above);
            _buses.Add(bus);
            _byName.Add(name, bus);
            Reorder();
        }
        return bus;
    }

    /// <summary>Removes a bus. Its child buses play into its parent and its sounds into the master. False when there is no such bus.</summary>
    public bool Remove(string name)
    {
        if (name == MasterBus) throw new ArgumentException($"The '{MasterBus}' bus cannot be removed.", nameof(name));
        if (Find(name) is not { } bus) return false;
        lock (Sync)
        {
            foreach (var child in _buses.Where(child => child.Parent == bus)) child.Attach(bus.Parent);
            _buses.Remove(bus);
            _byName.Remove(name);
            Reorder();
        }
        return true;
    }

    /// <summary>The names of the snapshots.</summary>
    public IReadOnlyCollection<string> Snapshots => _snapshots.Keys;

    public AudioSnapshotSettings? FindSnapshot(string name) => _snapshots.GetValueOrDefault(name);

    /// <summary>Adds a snapshot, or replaces the one of that name. One in effect changes at once.</summary>
    public void SetSnapshot(AudioSnapshotSettings snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        snapshot.Validate();
        lock (Sync) _snapshots[snapshot.Name] = snapshot;
    }

    /// <summary>Removes a snapshot; when it is in effect the buses return to their own values.</summary>
    public bool RemoveSnapshot(string name)
    {
        if (!_snapshots.ContainsKey(name)) return false;
        if (Snapshot == name) TransitionTo(null);
        lock (Sync) return _snapshots.Remove(name);
    }

    /// <summary>The snapshot in effect or on its way, or null when the buses have their own values.</summary>
    public string? Snapshot { get; private set; }

    /// <summary>True while the listener is in water that muffles the sound, whatever <see cref="Snapshot"/> is in effect.</summary>
    public bool IsUnderwater { get; internal set; }

    /// <summary>How far the last <see cref="TransitionTo"/> has come, from 0 to 1.</summary>
    public float TransitionProgress => _duration <= 0 ? 1 : Math.Clamp(_elapsed / _duration, 0, 1);

    /// <summary>
    /// Moves the buses to <paramref name="snapshot"/> over <paramref name="seconds"/>, from wherever they are, or back to
    /// their own values when it is null. It runs in real time, also while <c>App.Time.Scale</c> pauses the game.
    /// </summary>
    /// <exception cref="ArgumentException">There is no such snapshot.</exception>
    public void TransitionTo(string? snapshot, float seconds = 0)
    {
        if (snapshot is not null && !_snapshots.ContainsKey(snapshot)) throw new ArgumentException($"The mixer has no snapshot '{snapshot}'.", nameof(snapshot));
        if (!float.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "A transition takes zero or more seconds.");
        lock (Sync)
        {
            _from = _buses.ToDictionary(bus => bus.Name, StateOf, StringComparer.Ordinal);
            Snapshot = snapshot;
            _elapsed = 0;
            _duration = seconds;
            Refresh();
        }
    }

    /// <summary>Starts a session, or ends one: the given settings, no solo, and user volumes from <paramref name="settings"/> or none.</summary>
    internal void Start(AudioMixerSettings? mixer, Func<SaveSection>? settings)
    {
        _settings = null;
        lock (Sync) EndSnapshot();
        foreach (var bus in _buses) (bus.UserVolume, bus.Solo) = (1, false); // Nothing is saved without a section.
        Settings = mixer ?? new();
        _settings = settings;
        foreach (var bus in _buses) Restore(bus);
    }

    private void EndSnapshot()
    {
        Snapshot = null;
        _from = [];
        _elapsed = _duration = 0;
        (IsUnderwater, _submerged) = (false, 0);
    }

    internal void Save(AudioBus bus) => _settings?.Invoke().Section(SettingsSection).Set(bus.Name, bus.UserVolume);

    private void Restore(AudioBus bus)
    {
        if (_settings?.Invoke() is not { } saved || !saved.Has(SettingsSection)) return;
        if (saved.Section(SettingsSection).TryGet<float>(bus.Name, out var volume)) bus.RestoreUserVolume(volume);
    }

    /// <summary>Moves transitions and ducking on by <paramref name="seconds"/> and works out what each bus does now.</summary>
    internal void Advance(float seconds)
    {
        lock (Sync)
        {
            if (_elapsed < _duration) _elapsed += seconds;
            _submerged = Math.Clamp(_submerged + (IsUnderwater ? seconds : -seconds) / DiveSeconds, 0, 1);
            foreach (var bus in _buses) bus.Duck(this, seconds);
            Refresh();
        }
    }

    /// <summary>Works out the values in effect. Parents come before their children.</summary>
    internal void Refresh()
    {
        AnySolo = false;
        foreach (var bus in _buses) AnySolo |= bus.Solo;
        for (var index = _order.Length - 1; index >= 0; index--) _order[index].Resolve(StateOf(_order[index]), AnySolo);
    }

    internal void Reorder()
    {
        _order = [.. _buses.OrderByDescending(bus => bus.Depth)];
        Refresh();
    }

    private AudioBusState StateOf(AudioBus bus)
    {
        var target = Snapshot is { } name && _snapshots[name].Buses.TryGetValue(bus.Name, out var state) ? state : AudioBusState.Neutral;
        var set = AudioBusState.Lerp(_from.GetValueOrDefault(bus.Name) ?? AudioBusState.Neutral, target, TransitionProgress);
        // A script that chose the underwater snapshot itself does not get it twice.
        if (_submerged <= 0 || Snapshot == UnderwaterSnapshot
            || !(_snapshots.GetValueOrDefault(UnderwaterSnapshot) ?? Muffled).Buses.TryGetValue(bus.Name, out var water)) return set;
        water = AudioBusState.Lerp(AudioBusState.Neutral, water, _submerged);
        return new()
        {
            Volume = set.Volume * water.Volume,
            Pitch = set.Pitch * water.Pitch,
            LowPass = AudioFilter.LowPass(set.LowPass, water.LowPass),
            HighPass = AudioFilter.HighPass(set.HighPass, water.HighPass),
        };
    }

    private AudioBus Create(string name)
    {
        var bus = new AudioBus(this, name);
        Restore(bus);
        return bus;
    }
}

/// <summary>One bus of the <see cref="AudioMixer"/>.</summary>
public sealed class AudioBus
{
    private readonly AudioMixer _mixer;
    private AudioBus? _parent;
    private float _volume = 1, _userVolume = 1, _pitch = 1, _lowPass, _highPass;
    private bool _muted, _solo, _inSolo;
    private AudioReverbSettings? _reverb;
    private AudioCompressorSettings? _compressor;
    private AudioDuckingSettings[] _ducking = [];
    // Seconds in which a meter falls to a tenth, and over which it averages.
    private const float PeakFall = 0.4f, RmsWindow = 0.15f;
    private float _square;
    // One envelope per entry of Ducking: 0 untouched, 1 fully ducked.
    private float[] _ducked = [];

    internal AudioBus(AudioMixer mixer, string name) => (_mixer, Name) = (mixer, name);

    public string Name { get; }

    /// <summary>The bus this one plays into; null for the master.</summary>
    /// <exception cref="ArgumentException">The new parent is this bus or one below it, or this is the master.</exception>
    public AudioBus? Parent
    {
        get => _parent;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (Name == AudioMixer.MasterBus) throw new ArgumentException("The master bus has no parent.");
            if (value._mixer != _mixer || _mixer.Find(value.Name) != value) throw new ArgumentException($"Bus '{value.Name}' is not in this mixer.");
            for (var above = value; above is not null; above = above.Parent)
                if (above == this) throw new ArgumentException($"Bus '{Name}' cannot play into '{value.Name}', which is below it.");
            lock (_mixer.Sync)
            {
                _parent = value;
                _mixer.Reorder();
            }
        }
    }

    internal void Attach(AudioBus? parent) => _parent = parent;

    /// <summary>Loudness as a factor, 1 unchanged, as the game sets it.</summary>
    public float Volume { get => _volume; set => _volume = Checked(value, 0, AudioBusSettings.MaxVolume); }

    /// <summary>
    /// The volume the player chose, a factor on top of <see cref="Volume"/>. It is kept in <c>App.Settings</c> and comes
    /// back the next time the game starts: bind the sliders of a settings menu to it.
    /// </summary>
    public float UserVolume
    {
        get => _userVolume;
        set
        {
            _userVolume = Checked(value, 0, AudioBusSettings.MaxVolume);
            _mixer.Save(this);
        }
    }

    public bool Muted { get => _muted; set => _muted = value; }

    /// <summary>While any bus is solo, only sounds on solo buses and the buses below them are heard.</summary>
    public bool Solo { get => _solo; set => _solo = value; }

    /// <summary>Speed and pitch of the sounds under the bus, on top of their own.</summary>
    public float Pitch { get => _pitch; set => _pitch = Checked(value, AudioBusSettings.MinPitch, AudioBusSettings.MaxPitch); }

    /// <summary>Cuts what lies above this frequency in Hz. 0 is off.</summary>
    public float LowPass { get => _lowPass; set => _lowPass = Cutoff(value); }

    /// <summary>Cuts what lies below this frequency in Hz. 0 is off.</summary>
    public float HighPass { get => _highPass; set => _highPass = Cutoff(value); }

    /// <summary>Reverberation added to the bus, or null.</summary>
    public AudioReverbSettings? Reverb
    {
        get => _reverb;
        set
        {
            value?.Validate();
            _reverb = value;
        }
    }

    /// <summary>A compressor or limiter on the bus, or null.</summary>
    public AudioCompressorSettings? Compressor
    {
        get => _compressor;
        set
        {
            value?.Validate();
            _compressor = value;
        }
    }

    /// <summary>The buses that turn this one down while they play. One that does not exist has no effect.</summary>
    public IReadOnlyList<AudioDuckingSettings> Ducking
    {
        get => _ducking;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            foreach (var duck in value)
            {
                duck.Validate();
                if (duck.By == Name) throw new ArgumentException($"Bus '{Name}' cannot duck itself.");
            }
            lock (_mixer.Sync)
            {
                _ducking = [.. value];
                _ducked = new float[value.Count];
            }
        }
    }

    /// <summary>The loudest sample the bus gave out lately, after its volume: 1 is full scale. It falls back within half a second.</summary>
    public float Peak { get; private set; }

    /// <summary>The average level of what the bus gave out lately, after its volume. A full-scale sine reads 0.71.</summary>
    public float Rms { get; private set; }

    /// <summary>The volume in effect: <see cref="Volume"/>, <see cref="UserVolume"/>, the snapshot, ducking and <see cref="Muted"/>, without the parents'.</summary>
    public float EffectiveVolume { get; private set; } = 1;

    /// <summary>What ducking leaves of the volume now, 1 while no other bus turns this one down.</summary>
    public float DuckedVolume { get; private set; } = 1;

    /// <summary>The volume of a sound on this bus on its way to the master, before filters and compressors.</summary>
    internal float PathVolume { get; private set; } = 1;
    internal float PathPitch { get; private set; } = 1;
    internal float EffectiveLowPass { get; private set; }
    internal float EffectiveHighPass { get; private set; }
    /// <summary>False when another bus is solo.</summary>
    internal bool Heard { get; private set; } = true;
    /// <summary>The peak of the last block alone, which ducking follows.</summary>
    internal float Level { get; private set; }
    /// <summary>What the backend keeps for the bus.</summary>
    internal object? Backend { get; set; }

    /// <summary>Takes the highest sample and the mean square of a block that lasted <paramref name="seconds"/>.</summary>
    internal void Meter(float peak, float square, float seconds)
    {
        Level = peak;
        Peak = MathF.Max(peak, Peak * MathF.Pow(0.1f, seconds / PeakFall)) is var held && held < 1e-6f ? 0 : held;
        _square += (square - _square) * (1 - MathF.Exp(-seconds / RmsWindow));
        Rms = _square < 1e-12f ? 0 : MathF.Sqrt(_square);
    }

    internal int Depth => _parent is null ? 0 : _parent.Depth + 1;

    internal AudioBusSettings Settings => new()
    {
        Name = Name, Parent = Parent?.Name, Volume = _volume, Muted = _muted, Pitch = _pitch, LowPass = _lowPass, HighPass = _highPass,
        Reverb = _reverb, Compressor = _compressor, Ducking = _ducking,
    };

    internal void Apply(AudioBusSettings settings)
    {
        (_volume, _muted, _pitch, _lowPass, _highPass) = (settings.Volume, settings.Muted, settings.Pitch, settings.LowPass, settings.HighPass);
        (_reverb, _compressor) = (settings.Reverb, settings.Compressor);
        if (_ducking.AsSpan().SequenceEqual(settings.Ducking)) return;
        _ducking = settings.Ducking;
        _ducked = new float[_ducking.Length];
    }

    internal void RestoreUserVolume(float value)
    {
        if (float.IsFinite(value)) _userVolume = Math.Clamp(value, 0, AudioBusSettings.MaxVolume);
    }

    internal void Duck(AudioMixer mixer, float seconds)
    {
        var volume = 1f;
        for (var index = 0; index < _ducking.Length; index++)
        {
            var duck = _ducking[index];
            var playing = mixer.Find(duck.By) is { } cause && cause.Level > duck.Threshold;
            var time = playing ? duck.Attack : duck.Release;
            var step = time <= 0 ? 1 : seconds / time;
            _ducked[index] = Math.Clamp(_ducked[index] + (playing ? step : -step), 0, 1);
            volume *= float.Lerp(1, duck.Volume, _ducked[index]);
        }
        DuckedVolume = volume;
    }

    internal void Resolve(AudioBusState state, bool anySolo)
    {
        EffectiveVolume = _muted ? 0 : _volume * _userVolume * state.Volume * DuckedVolume;
        EffectiveLowPass = AudioFilter.LowPass(_lowPass, state.LowPass);
        EffectiveHighPass = AudioFilter.HighPass(_highPass, state.HighPass);
        PathVolume = _parent is null ? 1 : EffectiveVolume * _parent.PathVolume;
        PathPitch = _pitch * state.Pitch * (_parent?.PathPitch ?? 1);
        _inSolo = _solo || _parent is { _inSolo: true };
        Heard = !anySolo || _inSolo;
    }

    private static float Checked(float value, float minimum, float maximum) => float.IsFinite(value) ? Math.Clamp(value, minimum, maximum)
        : throw new ArgumentOutOfRangeException(nameof(value), value, "A bus value must be a finite number.");

    private static float Cutoff(float value) => Checked(value, 0, float.MaxValue) is var cutoff && cutoff <= 0 ? 0
        : Math.Clamp(cutoff, AudioBusSettings.MinCutoff, AudioBusSettings.MaxCutoff);
}
