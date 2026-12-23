using System.Numerics;
using Vultured;
using Vultured.Audio;

namespace Scripts;

/// <summary>
/// The game: spawns a coin at every child node, times the player from the first coin and keeps the best time in the
/// settings, which survive a restart. Move, add or remove the children to change where coins appear.
/// </summary>
public sealed class CoinHunt : Behaviour
{
    private const string BestTime = "bestTime";

    [Asset(AssetKind.Prefab)]
    public string CoinPrefab = "Coin.prefab.json";

    private readonly List<Node> _coins = [];
    private Vector3[] _spots = [];
    private SoundBuffer _pickUp = null!;
    private SoundBuffer _finish = null!;
    private float _seconds;
    private float _best;
    private bool _restartWasDown;

    public override void Start()
    {
        _spots = [.. Node.Children.Select(spot => spot.WorldMatrix.Translation)];
        _best = App.Settings.Get(BestTime, 0f);
        // Synthesised, so the project needs no sound files. App.PlaySoundEffect plays a WAV from Assets.
        _pickUp = App.CreateSound(ToneSynth.Beep(988, 0.12f, 0.25f));
        _finish = App.CreateSound(ToneSynth.Beep(1319, 0.5f, 0.3f));
        // The pool makes the coins ahead, so none is built while playing.
        App.Prefabs.Prewarm(CoinPrefab, _spots.Length);
        Restart();
    }

    private void Restart()
    {
        foreach (var coin in _coins) App.Prefabs.Despawn(coin);
        _coins.Clear();
        foreach (var spot in _spots) _coins.Add(App.Prefabs.Spawn(CoinPrefab, spot, parent: Node));
        _seconds = 0;
    }

    /// <summary>Called by a <see cref="Coin"/> when the player touches it.</summary>
    public void Collect(Node coin)
    {
        if (!_coins.Remove(coin)) return;
        App.Prefabs.Despawn(coin);
        App.PlaySound(_coins.Count > 0 ? _pickUp : _finish);
        if (_coins.Count > 0 || _best > 0 && _seconds >= _best) return;
        _best = _seconds;
        App.Settings.Set(BestTime, _best);
    }

    public override void Update(Time time)
    {
        if (_coins.Count > 0 && _coins.Count < _spots.Length) _seconds += time.Delta;
        var restart = App.InputBindings.IsDown("Restart");
        if (restart && !_restartWasDown) Restart();
        _restartWasDown = restart;

        // The canvas is drawn anew every frame, in window pixels from the top left.
        var white = new Vector4(1, 1, 1, 1);
        App.Canvas.DrawRect(new(20, 20), new(290, 84), new(0, 0, 0, 0.45f));
        App.Canvas.DrawText($"Coins {_spots.Length - _coins.Count}/{_spots.Length}   {_seconds:0.0} s", new(34, 28), 26, white);
        App.Canvas.DrawText(_best > 0 ? $"Best {_best:0.0} s" : "Collect every coin", new(34, 66), 20, new(1, 0.8f, 0.35f, 1));
        var help = _coins.Count == 0 ? "All found! Press R to play again" : "Click to look, WASD to walk, Shift to run, Space to jump";
        App.Canvas.DrawText(help, new(App.Canvas.Size.X / 2, App.Canvas.Size.Y - 48), 20, white, TextAlign.Center);
    }
}
