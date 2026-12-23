using System.Numerics;
using Vultured;
using Vultured.Audio;

namespace Scripts;

/// <summary>
/// Times laps through the gates below this node, in their order in the hierarchy; the first is the start and finish line.
/// The best lap is kept in the settings, which survive a restart. Duplicate a gate to add a checkpoint.
/// </summary>
public sealed class LapTimer : Behaviour
{
    private const string BestLap = "bestLap";

    private SoundBuffer _gate = null!;
    private SoundBuffer _lap = null!;
    private int _next;
    private bool _running;
    private float _seconds;
    private float _last;
    private float _best;

    public override void Start()
    {
        _best = App.Settings.Get(BestLap, 0f);
        _gate = App.CreateSound(ToneSynth.Beep(660, 0.12f, 0.25f));
        _lap = App.CreateSound(ToneSynth.Beep(990, 0.35f, 0.3f));
    }

    /// <summary>Forgets the lap in progress.</summary>
    public void Restart() => (_running, _next, _seconds) = (false, 0, 0);

    /// <summary>Called by a <see cref="Checkpoint"/>. Gates out of order do not count, so there are no short cuts.</summary>
    public void Pass(Node gate)
    {
        if (gate != Node.Children[_next]) return;
        App.PlaySound(_next == 0 ? _lap : _gate);
        if (_next == 0)
        {
            if (_running)
            {
                _last = _seconds;
                if (_best == 0 || _last < _best) App.Settings.Set(BestLap, _best = _last);
            }
            (_running, _seconds) = (true, 0);
        }
        _next = (_next + 1) % Node.Children.Count;
    }

    public override void Update(Time time)
    {
        if (_running) _seconds += time.Delta;
        App.Canvas.DrawRect(new(20, 20), new(250, 112), new(0, 0, 0, 0.45f));
        App.Canvas.DrawText($"Lap {Show(_seconds)}", new(34, 28), 28, Vector4.One);
        App.Canvas.DrawText($"Last {Show(_last)}", new(34, 68), 20, new(0.8f, 0.85f, 0.9f, 1));
        App.Canvas.DrawText($"Best {Show(_best)}", new(34, 96), 20, new(1, 0.8f, 0.35f, 1));
    }

    private static string Show(float seconds) => seconds == 0 ? "--" : $"{(int)seconds / 60}:{seconds % 60:00.00}";
}
