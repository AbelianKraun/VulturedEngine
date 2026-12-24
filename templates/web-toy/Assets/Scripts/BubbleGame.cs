using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Audio;

namespace Scripts;

/// <summary>
/// The game: spawns bubbles, pops the one under a click and counts the score of a round. It uses only what the web
/// player has, so the same project runs on the desktop and in a page: build it with File, Build project, Web.
/// </summary>
public sealed class BubbleGame : Behaviour
{
    private const string BestScore = "bestScore";
    private const float Top = 8.5f;

    // A pentatonic scale: any order of pops sounds like a tune.
    private static readonly float[] Notes = [523, 587, 659, 784, 880, 1047];

    [Asset(AssetKind.Prefab)]
    public string BubblePrefab = "Bubble.prefab.json";
    [Range(5, 120), Tooltip("Seconds in a round.")]
    public float RoundLength = 40;
    [Range(0.1, 3), Tooltip("Seconds between bubbles at the start. They come faster towards the end.")]
    public float SpawnInterval = 0.8f;

    private readonly Random _random = new(7);
    private readonly List<Node> _bubbles = [];
    private SoundBuffer[] _sounds = [];
    private float _left;
    private float _untilSpawn;
    private int _score;
    private int _best;
    private bool _mouseWasDown;

    public override void Start()
    {
        _best = App.Settings.Get(BestScore, 0);
        _sounds = [.. Notes.Select(note => App.CreateSound(ToneSynth.Beep(note, 0.16f, 0.3f)))];
        App.Prefabs.Prewarm(BubblePrefab, 12);
        _left = RoundLength;
    }

    public override void Update(Time time)
    {
        var mouse = Input.Mice.FirstOrDefault();
        var down = mouse?.IsButtonPressed(MouseButton.Left) == true;
        var clicked = down && !_mouseWasDown;
        _mouseWasDown = down;

        if (_left > 0) Play(time.Delta, clicked ? mouse!.Position : null);
        else if (clicked) (_left, _score) = (RoundLength, 0);

        var center = App.Canvas.Size.X / 2;
        // On a phone, clear of the notch and the home bar. A tap is a click of the left button.
        var (safe, click) = (App.Window.SafeArea, App.Window.IsHandheld ? "Tap" : "Click");
        App.Canvas.DrawText($"{_score}", new(center, safe.Top + 20), 56, Vector4.One, TextAlign.Center);
        App.Canvas.DrawText($"Best {_best}    {MathF.Ceiling(MathF.Max(_left, 0)):0} s", new(center, safe.Top + 88), 22, new(1, 0.8f, 0.9f, 1), TextAlign.Center);
        var help = _left > 0 ? $"{click} the bubbles" : $"Time is up. {click} to play again";
        App.Canvas.DrawText(help, new(center, App.Canvas.Size.Y - safe.Bottom - 52), 24, Vector4.One, TextAlign.Center);
    }

    private void Play(float seconds, Vector2? click)
    {
        _left -= seconds;
        _untilSpawn -= seconds;
        if (_untilSpawn <= 0)
        {
            Spawn();
            _untilSpawn = SpawnInterval * float.Lerp(0.45f, 1, _left / RoundLength);
        }
        foreach (var bubble in _bubbles.Where(bubble => bubble.Transform.Position.Y > Top).ToArray()) Remove(bubble);
        if (click is { } position && Under(position) is { } hit)
        {
            // Small bubbles are harder to hit and worth more.
            _score += hit.Transform.Scale.X < 0.9f ? 3 : 1;
            App.PlaySound(_sounds[_random.Next(_sounds.Length)]);
            Remove(hit);
        }
        if (_left > 0) return;
        foreach (var bubble in _bubbles.ToArray()) Remove(bubble);
        if (_score <= _best) return;
        _best = _score;
        App.Settings.Set(BestScore, _best);
    }

    private void Spawn()
    {
        var position = new Vector3(_random.NextSingle() * 7 - 3.5f, -0.8f, _random.NextSingle() * 3 - 2);
        var size = 0.6f + _random.NextSingle() * 0.8f;
        // The pool reuses popped bubbles; configure runs before Start of the scripts on the instance.
        _bubbles.Add(App.Prefabs.Spawn(BubblePrefab, position, configure: node =>
        {
            node.Transform.Scale = new(size);
            node.SetBehaviourField<Bubble>(nameof(Bubble.RiseSpeed), 1.9f - size * 0.6f);
        }));
    }

    private void Remove(Node bubble)
    {
        _bubbles.Remove(bubble);
        App.Prefabs.Despawn(bubble);
    }

    /// <summary>The nearest bubble under a mouse position, which is in pixels; the canvas has its size in units of the interface scale.</summary>
    private Node? Under(Vector2 position)
    {
        var ray = Scene.MainCamera.ScreenPointToRay(position, App.Canvas.Size * App.Canvas.Scale);
        Node? nearest = null;
        var distance = float.PositiveInfinity;
        foreach (var bubble in _bubbles)
        {
            // A sphere is hit when the ray's closest point to its centre lies within its radius.
            var toCentre = bubble.Transform.Position - ray.Origin;
            var along = Vector3.Dot(toCentre, ray.Direction);
            var radius = bubble.Transform.Scale.X / 2;
            if (along <= 0 || along >= distance || (toCentre - ray.Direction * along).LengthSquared() > radius * radius) continue;
            (nearest, distance) = (bubble, along);
        }
        return nearest;
    }
}
