namespace Vultured.Editor;

/// <summary>What the editor records during Play, apart from the recorders of the game: the active scene, which it can show again while the game is paused.</summary>
internal sealed class PlayRecorder
{
    private AppServices? _app;
    private Recorder? _recorder;

    /// <summary>Whether it records. It stays on from one Play to the next.</summary>
    public bool Enabled { get; private set; }
    /// <summary>How fast the shown moment moves while the game is paused, in seconds of game per second; negative is backwards.</summary>
    public float Speed { get; set; }
    /// <summary>The marked stretch, or null for all of it.</summary>
    public double? From { get; private set; }
    public double? To { get; private set; }

    public bool HasFrames => _recorder is { Frames: > 0 };
    public bool ShowsPast => _recorder is { State: RecorderState.Rewinding };
    public double Begin => _recorder?.Begin ?? 0;
    public double End => _recorder?.End ?? 0;
    public double Cursor => _recorder?.Cursor ?? 0;
    public long Bytes => _recorder?.Bytes ?? 0;

    /// <summary>Turning it on starts a new recording. Turning it off keeps what there is until Play stops.</summary>
    public void Toggle()
    {
        Enabled = !Enabled;
        if (Enabled) Start();
        else _recorder?.Stop();
    }

    /// <summary>Once per frame, before the clock of Play moves on. The game goes on from the moment that is shown.</summary>
    /// <param name="app">The services of the active scene; null outside Play.</param>
    public void Update(AppServices? app, PlayClock? clock, float seconds)
    {
        if (app != _app)
        {
            // The recorder of the old scene ended with it.
            (_app, _recorder, Speed) = (app, null, 0);
            (From, To) = (null, null);
            if (Enabled) Start();
        }
        if (clock?.Running == true)
        {
            Speed = 0;
            _recorder?.Resume();
        }
        else if (Speed != 0 && _recorder is { } recorder)
        {
            recorder.Seek(recorder.Cursor + seconds * Speed);
            if (Speed < 0 ? recorder.Cursor <= recorder.Begin : recorder.Cursor >= recorder.End) Speed = 0;
        }
    }

    private void Start()
    {
        if (_app is null) return;
        _recorder ??= _app.CreateRecorder();
        _recorder.Start();
        (From, To) = (null, null);
    }

    /// <summary>Shows a moment. The clock must be paused.</summary>
    public void Seek(double seconds) => _recorder?.Seek(seconds);

    /// <summary>Goes back to the moment at which the game was paused.</summary>
    public void Return()
    {
        Speed = 0;
        _recorder?.Cancel();
    }

    public void MarkFrom()
    {
        From = Cursor;
        if (To <= From) To = null;
    }

    public void MarkTo()
    {
        To = Cursor;
        if (From >= To) From = null;
    }

    public void ClearMarks() => (From, To) = (null, null);

    /// <summary>Writes the marked stretch as an asset and returns its key.</summary>
    /// <param name="name">Path under Assets/. It ends in .replay for a replay file, and in .glb for a model with one clip.</param>
    /// <param name="nodes">The nodes to save with everything below them; none saves the whole scene.</param>
    public string Save(string name, IReadOnlyCollection<Guid> nodes)
    {
        if (_app is not { } app || _recorder is not { } recorder) throw new InvalidOperationException("Nothing is recorded yet.");
        var chosen = SceneEditing.Traverse(app.Recorders.Scene.Root).Where(node => nodes.Contains(node.Id)).ToArray();
        if (nodes.Count > 0 && chosen.Length == 0) throw new ArgumentException("The selected objects are not in the scene that plays.");
        if (chosen.Contains(app.Recorders.Scene.Root)) chosen = [];
        return Save(app, recorder.Capture(From, To, chosen), name);
    }

    public static string Save(AppServices app, Recording recording, string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        Recording.Extension => app.SaveReplay(recording, name),
        ".glb" => app.SaveClip(recording, name),
        _ => throw new ArgumentException("A recording is saved as .glb or .replay."),
    };
}
