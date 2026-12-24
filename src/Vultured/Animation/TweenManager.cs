namespace Vultured.Animation;

/// <summary>
/// Owns running tweens and advances them once per frame (<see cref="Update(Time)"/>). A tween that finishes is
/// dropped. Tweens may be started and killed from inside callbacks. Not thread-safe.
/// </summary>
public sealed class TweenManager
{
    private readonly List<ITween> _running = [];
    private readonly List<ITween> _added = [];
    private readonly HashSet<ITween> _killed = [];
    private bool _updating;

    /// <summary>Multiplies the time every tween sees; 0 pauses them all.</summary>
    public float TimeScale { get; set; } = 1f;

    public int Count => _running.Count + _added.Count - _killed.Count;

    /// <summary>Starts a tween (it plays from the next <see cref="Update(float)"/>) and returns it.</summary>
    public TTween Run<TTween>(TTween tween) where TTween : ITween
    {
        (_updating ? _added : _running).Add(tween);
        _killed.Remove(tween);
        return tween;
    }

    internal bool Runs(ITween tween) => (_running.Contains(tween) || _added.Contains(tween)) && !_killed.Contains(tween);

    /// <summary>Stops a tween where it is, without finishing it or calling its completion callback.</summary>
    public void Kill(ITween tween)
    {
        if (_updating)
        {
            if (_running.Contains(tween) || _added.Contains(tween)) _killed.Add(tween);
            return;
        }
        _running.Remove(tween);
    }

    public void KillAll()
    {
        if (_updating)
        {
            foreach (var tween in _running) _killed.Add(tween);
            foreach (var tween in _added) _killed.Add(tween);
            return;
        }
        _running.Clear();
    }

    public void Update(Time time) => Update(time.Delta);

    public void Update(float deltaSeconds)
    {
        var scaled = deltaSeconds * TimeScale;
        _updating = true;
        try
        {
            for (var i = 0; i < _running.Count; i++)
            {
                var tween = _running[i];
                if (_killed.Contains(tween)) continue;
                tween.Advance(scaled);
            }
        }
        finally
        {
            _updating = false;
            _running.RemoveAll(t => t.IsFinished || _killed.Contains(t));
            _running.AddRange(_added.Where(t => !_killed.Contains(t)));
            _added.Clear();
            _killed.Clear();
        }
    }
}
