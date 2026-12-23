namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>
    /// The buses every sound goes through, shared by the scenes of the running game: volumes, mute, solo, filters, reverb,
    /// compressors, ducking and snapshots. <c>App.Mixer["Music"].UserVolume</c> is the one a settings menu changes.
    /// </summary>
    public AudioMixer Mixer => Audio.Mixer;

    /// <summary>The music of the game, which plays on while scenes change: streamed files with crossfades and loop points.</summary>
    public MusicPlayer Music
    {
        get
        {
            var music = Audio.Music;
            music.Open = OpenAudioStream;
            return music;
        }
    }

    /// <summary>
    /// The voice of <paramref name="node"/>'s Audio source component, or null when it has none or no clip. The component's
    /// settings set it again when they change; its volume and place follow the node every frame.
    /// </summary>
    public AudioSource? GetAudioSource(Node node) => SceneAudio?.Find(node);

    /// <summary>
    /// The Acoustic zone component of <paramref name="node"/> at runtime, or null when it has none. Add or remove the
    /// component through <see cref="Node.Components"/>.
    /// </summary>
    public AcousticZone? GetAcousticZone(Node node) => node.Runtime.AcousticZone;

    /// <summary>
    /// Opens a sound file under Assets to play it while it is decoded, for sounds too long to keep in memory. Play it with
    /// an <see cref="AudioSource"/> of its own, and dispose the source and then the stream.
    /// </summary>
    /// <exception cref="FileNotFoundException">There is no such file.</exception>
    public AudioStream OpenAudioStream(string key) => (OpenStream ?? throw new InvalidOperationException("This host opens no audio streams."))(key);

    internal Func<string, AudioStream>? OpenStream { get; init; }
    internal SceneAudio? SceneAudio { get; init; }
}
