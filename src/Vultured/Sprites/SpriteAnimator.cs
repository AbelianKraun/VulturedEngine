namespace Vultured;

/// <summary>The runtime half of the Sprite animator component: which clip and frame its node's sprite shows.</summary>
public sealed class SpriteAnimator
{
    private readonly Node _node;
    private readonly List<AnimationEvent> _raised = [];
    private string? _authored, _missing;
    private bool _started, _seen, _entered;
    private SpriteClip? _clip;
    private int _frame;
    private float _elapsed;
    private bool _backward;

    internal SpriteAnimator(Node node) => _node = node;

    /// <summary>The component's settings. Assigning them is the same as replacing <see cref="NodeComponents.SpriteAnimator"/>.</summary>
    public SpriteAnimatorSettings Settings
    {
        get => _node.Components?.SpriteAnimator ?? throw new InvalidOperationException($"Node '{_node.Name}' has no Sprite animator component.");
        set => _node.Components = (_node.Components ?? new()) with { SpriteAnimator = value ?? throw new ArgumentNullException(nameof(value)) };
    }

    /// <summary>The name of the clip shown, or null before the first one.</summary>
    public string? Clip { get; private set; }
    /// <summary>Whether the clip moves on. False once a <see cref="SpriteLoop.Once"/> clip has ended.</summary>
    public bool Playing { get; private set; }
    /// <summary>Whether a <see cref="SpriteLoop.Once"/> clip has shown its last frame to the end.</summary>
    public bool Finished { get; private set; }

    /// <summary>Playback rate: 1 is the authored speed and 0 holds the frame.</summary>
    public float Speed
    {
        get => Settings.Speed;
        set
        {
            if (!(value >= 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "The speed cannot be negative.");
            if (Settings.Speed != value) Settings = Settings with { Speed = value };
        }
    }

    /// <summary>The number of the frame shown, from 0. Assigning it shows that frame from its beginning without raising its event.</summary>
    public int Frame
    {
        get => _frame;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            (_frame, _elapsed, _entered, Finished) = (value, 0, true, false);
            Show();
        }
    }

    /// <summary>Mirrors the sprite left to right, such as a character that turns round.</summary>
    public bool FlipX
    {
        get => Sprite?.Settings.FlipX ?? false;
        set { if (Sprite is { } sprite && sprite.Settings.FlipX != value) sprite.Settings = sprite.Settings with { FlipX = value }; }
    }

    /// <summary>Mirrors the sprite top to bottom.</summary>
    public bool FlipY
    {
        get => Sprite?.Settings.FlipY ?? false;
        set { if (Sprite is { } sprite && sprite.Settings.FlipY != value) sprite.Settings = sprite.Settings with { FlipY = value }; }
    }

    /// <summary>The clips that <see cref="Play"/> finds: the component's, then those of the sprite's texture.</summary>
    public IEnumerable<SpriteClip> Clips
    {
        get
        {
            var own = Settings.Clips;
            return SheetClips.Count == 0 ? own : own.Concat(SheetClips.Where(clip => own.All(other => other.Name != clip.Name)));
        }
    }

    private Sprite? Sprite => _node.Runtime.Sprite;
    private IReadOnlyList<SpriteClip> SheetClips => (Sprite is { } sprite ? sprite.Texture ?? sprite.DrawnTexture : null)?.Sprites?.Clips ?? [];

    /// <summary>
    /// Shows the clip called <paramref name="name"/> from its first frame, at once: sprites do not blend. Calling it every
    /// frame with the clip that already plays changes nothing, unless <paramref name="restart"/> is set. An unknown name
    /// logs a warning and leaves the sprite as it is.
    /// </summary>
    public void Play(string name, bool restart = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (Playing && !restart && Clip == name) return;
        if (Find(name) is null && !AwaitsTexture)
        {
            WarnMissing(name);
            return;
        }
        _started = true;
        (Clip, Playing, Finished) = (name, true, false);
        (_clip, _frame, _elapsed, _entered, _backward) = (null, 0, 0, false, false);
        Show();
    }

    /// <summary>Holds the frame shown. <see cref="Resume"/> goes on from it and <see cref="Play"/> starts again.</summary>
    public void Stop()
    {
        _started = true;
        Playing = false;
    }

    /// <summary>Goes on from the frame <see cref="Stop"/> held.</summary>
    public void Resume()
    {
        if (Clip is not null && !Finished) Playing = true;
    }

    /// <summary>The events of the last <see cref="Advance"/>, in order.</summary>
    internal IReadOnlyList<AnimationEvent> RaisedEvents => _raised;

    /// <summary>Moves the clip on and shows its frame.</summary>
    internal void Advance(float seconds)
    {
        _raised.Clear();
        if (_node.Components?.SpriteAnimator is not { Enabled: true } settings) return;
        if (!_started)
        {
            // The first clip may still have to arrive with the texture.
            if (!settings.Play) _started = true;
            else if ((settings.Clip ?? Clips.FirstOrDefault()?.Name) is { Length: > 0 } first) Play(first);
        }
        else if (_seen && settings.Clip != _authored && settings.Clip is { Length: > 0 } changed) Play(changed);
        (_authored, _seen) = (settings.Clip, true);
        if (Clip is null || !Resolve() || _clip!.Frames.Length == 0) return;
        if (_frame >= _clip.Frames.Length) (_frame, _elapsed) = (0, 0);
        if (Playing)
        {
            if (!_entered) Enter();
            var total = 0f;
            foreach (var frame in _clip.Frames) total += Length(frame);
            // A pause of the program skips whole turns, so one step never raises more events than two turns have.
            _elapsed += _clip.Loop == SpriteLoop.Once ? MathF.Min(seconds * settings.Speed, 2 * total) : seconds * settings.Speed % (2 * total);
            while (Playing && _elapsed >= Length(_clip.Frames[_frame])) Next();
        }
        Show();
    }

    internal void Write(RecordWriter state)
    {
        state.Write(Clip);
        state.Write((Playing ? 1 : 0) | (Finished ? 2 : 0) | (_started ? 4 : 0) | (_entered ? 8 : 0) | (_backward ? 16 : 0));
        state.Write(_frame);
        state.Write(_elapsed);
    }

    internal void Read(RecordReader state)
    {
        Clip = state.ReadString();
        var flags = state.ReadInt();
        (Playing, Finished, _started, _entered, _backward) = ((flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0, (flags & 8) != 0, (flags & 16) != 0);
        (_clip, _frame, _elapsed) = (null, state.ReadInt(), state.ReadFloat());
        Show();
    }

    private static float Length(SpriteFrame frame) => MathF.Max(frame.Duration, 0.001f);

    private void Next()
    {
        var last = _clip!.Frames.Length - 1;
        if (_clip.Loop == SpriteLoop.Once && _frame == last)
        {
            (Playing, Finished) = (false, true);
            _elapsed = Length(_clip.Frames[_frame]);
            return;
        }
        _elapsed -= Length(_clip.Frames[_frame]);
        if (_clip.Loop == SpriteLoop.PingPong && last > 0)
        {
            if (_frame == last) _backward = true;
            else if (_frame == 0) _backward = false;
            _frame += _backward ? -1 : 1;
        }
        else _frame = _frame == last ? 0 : _frame + 1;
        Enter();
    }

    private void Enter()
    {
        _entered = true;
        if (_clip!.Frames[_frame].Event is not { Length: > 0 } marker) return;
        var time = 0f;
        for (var index = 0; index < _frame; index++) time += Length(_clip.Frames[index]);
        _raised.Add(new(marker, _clip.Name, time, 1, "Base"));
    }

    private bool Resolve()
    {
        _clip = Find(Clip!);
        if (_clip is null && !AwaitsTexture) WarnMissing(Clip!);
        return _clip is not null;
    }

    private SpriteClip? Find(string name)
    {
        foreach (var clip in Settings.Clips)
            if (clip.Name == name) return clip;
        foreach (var clip in SheetClips)
            if (clip.Name == name) return clip;
        return null;
    }

    /// <summary>Whether the sprite's image, which may bring the clip, has not loaded yet.</summary>
    private bool AwaitsTexture => Sprite is { Texture: null, DrawnTexture: null, Settings.Texture: not null };

    private void WarnMissing(string name)
    {
        if (_missing == name) return;
        _missing = name;
        Log.Write(LogLevel.Warning, $"The sprite animator of '{_node.Name}' has no clip '{name}'.", new(LogTopic.Game, _node));
    }

    private void Show()
    {
        if (Clip is not null && Resolve() && _frame < _clip!.Frames.Length && Sprite is { } sprite) sprite.Region = _clip.Frames[_frame].Region;
    }
}
