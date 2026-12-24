using System.Numerics;

namespace Vultured;

public sealed partial class AudioDevice
{
    private readonly List<AudioSource> _sources = [];
    private readonly List<AcousticZone> _zones = [];
    private readonly List<Func<Vector3, Vector3, uint, Node?, bool>> _obstacles = [];
    private Vector3 _forward = -Vector3.UnitZ, _up = Vector3.UnitY;

    /// <summary>The buses every sound goes through; scripts reach it as <c>App.Mixer</c>.</summary>
    public AudioMixer Mixer { get; } = new();

    /// <summary>The music of the game; scripts reach it as <c>App.Music</c>.</summary>
    public MusicPlayer Music => _music ??= new(this);
    private MusicPlayer? _music;

    /// <summary>Overall volume, 0 and up: the <see cref="AudioBus.Volume"/> of the master bus.</summary>
    public float MasterGain { get => Mixer.Master.Volume; set => Mixer.Master.Volume = value; }

    /// <summary>Where the listener stands.</summary>
    public Vector3 ListenerPosition { get; private set; }

    /// <summary>What the acoustic zones around the listener do to the sounds placed in the world.</summary>
    public AcousticSurroundings Surroundings { get; private set; }

    /// <summary>Moves the listener, in world space. <paramref name="forward"/> and <paramref name="up"/> need not be normalized.</summary>
    public void SetListener(Vector3 position, Vector3 forward, Vector3 up)
    {
        (ListenerPosition, _forward, _up) = (position, forward, up);
        Listen(forward, up);
    }

    /// <summary>Adds a test for colliders between two points: from, to, layers and the node that makes the sound.</summary>
    internal void AddObstacles(Func<Vector3, Vector3, uint, Node?, bool> blocked) => _obstacles.Add(blocked);
    internal void RemoveObstacles(Func<Vector3, Vector3, uint, Node?, bool> blocked) => _obstacles.Remove(blocked);

    /// <summary>Once a frame, after the listener moved: music fades, water, acoustic zones and occlusion.</summary>
    internal void Update(IEnumerable<Scene> scenes, float seconds)
    {
        scenes = [.. scenes];
        Mixer.IsUnderwater = Submersion.At(scenes, ListenerPosition).Water is { Current.Underwater.MuffleSound: true };
        _music?.Update(seconds);
        _zones.Clear();
        foreach (var scene in scenes) AcousticZone.Collect(scene.Root, _zones);
        Surroundings = AcousticSurroundings.At(ListenerPosition, _zones);
        Listen(_forward, _up);
        for (var index = _sources.Count - 1; index >= 0; index--) _sources[index].Occlude(Blocked, seconds);
    }

    private bool Blocked(AudioSource source)
    {
        foreach (var blocked in _obstacles)
            if (blocked(ListenerPosition, source.Position!.Value, source.Occlusion!.LayerMask, source.Owner)) return true;
        return false;
    }

    /// <summary>Starts a game session with the project's mixer and the player's volumes.</summary>
    internal void Start(AudioMixerSettings? mixer, Func<SaveSection>? settings) => Mixer.Start(mixer, settings);

    /// <summary>Ends a session: no music, the default mixer and open air.</summary>
    internal void Reset()
    {
        _music?.Stop(0);
        Mixer.Start(null, null);
        Surroundings = default;
        Listen(_forward, _up);
    }
}
