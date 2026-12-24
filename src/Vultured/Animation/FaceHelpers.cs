namespace Vultured;

/// <summary>
/// Closes the eyes of a face now and then. Make one in <c>Start</c> and call <see cref="Update"/> from <c>Update</c>. It closes
/// the eyes over whatever clips and expressions do with them, and leaves them alone in between.
/// </summary>
public sealed class EyeBlink
{
    // The names that common exporters give to closed eyes: ARKit, VRM, VRChat, Mixamo and Character Creator.
    private static readonly string[][] KnownNames =
    [
        ["eyeBlinkLeft", "eyeBlinkRight"], ["eyeBlink_L", "eyeBlink_R"], ["Blink_Left", "Blink_Right"], ["Blink_L", "Blink_R"], ["Eye_Blink_L", "Eye_Blink_R"],
        ["blink"], ["vrc.blink"], ["Fcl_EYE_Close"], ["eyesClosed"],
    ];

    private readonly MorphTargets _face;
    private readonly string[] _targets;
    private readonly Random _random;
    private float _wait, _age;
    private bool _closing;

    /// <param name="targets">The targets that close the eyes; none looks for the names that common tools use.</param>
    /// <param name="seed">Where the pauses come from, so that two faces do not blink together.</param>
    /// <exception cref="ArgumentException">The face lacks one of the targets, or has none with a known name.</exception>
    public EyeBlink(MorphTargets face, IReadOnlyList<string>? targets = null, int seed = 0)
    {
        ArgumentNullException.ThrowIfNull(face);
        _face = face;
        _targets = targets is { Count: > 0 } ? [.. targets] : Known(face);
        if (_targets.FirstOrDefault(target => face.IndexOf(target) < 0) is { } missing) throw new ArgumentException($"The face has no target '{missing}'.", nameof(targets));
        _random = new(seed);
        _wait = Pause();
    }

    public IReadOnlyList<string> Targets => _targets;

    /// <summary>The shortest and longest pause between two blinks, in seconds.</summary>
    public float MinPause { get; set; } = 2;
    public float MaxPause { get; set; } = 6;

    /// <summary>Seconds that one blink takes, down and up again.</summary>
    public float Duration { get; set; } = 0.18f;

    /// <summary>How far the eyes are closed by the blink, 0 to 1.</summary>
    public float Closed { get; private set; }

    /// <summary>Blinks at once.</summary>
    public void Blink() => (_closing, _age) = (true, 0);

    public void Update(float seconds)
    {
        if (!_closing)
        {
            _wait -= seconds;
            if (_wait > 0) return;
            Blink();
        }
        _age += seconds;
        if (_age >= Duration)
        {
            Stop();
            return;
        }
        // The lids fall faster than they rise.
        var progress = _age / Duration;
        Closed = progress < 0.35f ? progress / 0.35f : (1 - progress) / 0.65f;
        foreach (var target in _targets) _face.Set(target, float.Lerp(_face.Below(target), 1, Closed));
    }

    /// <summary>Ends the blink that is on and gives the targets back. <see cref="Update"/> waits for the next one.</summary>
    public void Stop()
    {
        (_closing, Closed, _wait) = (false, 0, Pause());
        foreach (var target in _targets) _face.Clear(target);
    }

    private float Pause() => float.Lerp(MinPause, MathF.Max(MinPause, MaxPause), _random.NextSingle());

    private static string[] Known(MorphTargets face)
    {
        foreach (var names in KnownNames)
        {
            var found = names.Select(name => face.Names.FirstOrDefault(target => target.Equals(name, StringComparison.OrdinalIgnoreCase))).OfType<string>().ToArray();
            if (found.Length == names.Length) return found;
        }
        throw new ArgumentException("The face has no target with a known name for closed eyes. Pass their names.", nameof(face));
    }
}

/// <summary>
/// Mouth shapes driven by values: <see cref="Shape"/> says which one, and <see cref="Open"/> how much of it, for example from the
/// loudness of a voice. Make one in <c>Start</c> and call <see cref="Update"/> from <c>Update</c>.
/// </summary>
public sealed class Visemes
{
    private static readonly string[] Prefixes = ["viseme_", "vrc.v_"];
    private static readonly string[][] KnownNames = [["aa", "ih", "ou", "ee", "oh"], ["A", "I", "U", "E", "O"], ["Fcl_MTH_A", "Fcl_MTH_I", "Fcl_MTH_U", "Fcl_MTH_E", "Fcl_MTH_O"],
        ["jawOpen"], ["mouthOpen"]];

    private readonly MorphTargets _face;
    private readonly string[] _shapes;
    private readonly float[] _weights;
    private float _shape, _open;

    /// <param name="shapes">The mouth targets in the order that <see cref="Shape"/> counts them; none looks for the names that common tools use.</param>
    /// <exception cref="ArgumentException">The face lacks one of the targets, or has none with a known name.</exception>
    public Visemes(MorphTargets face, IReadOnlyList<string>? shapes = null)
    {
        ArgumentNullException.ThrowIfNull(face);
        _face = face;
        _shapes = shapes is { Count: > 0 } ? [.. shapes] : Known(face);
        if (_shapes.FirstOrDefault(shape => face.IndexOf(shape) < 0) is { } missing) throw new ArgumentException($"The face has no target '{missing}'.", nameof(shapes));
        _weights = new float[_shapes.Length];
    }

    public IReadOnlyList<string> Shapes => _shapes;

    /// <summary>The mouth shape by its place in <see cref="Shapes"/>. 1.5 is halfway between the second and the third.</summary>
    public float Shape
    {
        get => _shape;
        set => _shape = float.IsFinite(value) ? Math.Clamp(value, 0, _shapes.Length - 1) : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>How much of the shape shows: 0 is the closed mouth and 1 all of it.</summary>
    public float Open
    {
        get => _open;
        set => _open = float.IsFinite(value) ? Math.Clamp(value, 0, 1) : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>Seconds in which the mouth covers most of the way to a new value. 0 follows at once.</summary>
    public float Smoothing { get; set; } = 0.05f;

    /// <summary>Turns to a shape by its name.</summary>
    /// <exception cref="ArgumentException">It is not one of the <see cref="Shapes"/>.</exception>
    public void Show(string shape, float open = 1)
    {
        var index = Array.IndexOf(_shapes, shape);
        if (index < 0) throw new ArgumentException($"'{shape}' is not one of the mouth shapes.", nameof(shape));
        (Shape, Open) = (index, open);
    }

    public void Update(float seconds)
    {
        var step = Smoothing > 0 ? 1 - MathF.Exp(-MathF.Max(0, seconds) / Smoothing) : 1;
        for (var index = 0; index < _shapes.Length; index++)
        {
            _weights[index] += (MathF.Max(0, 1 - MathF.Abs(index - _shape)) * _open - _weights[index]) * step;
            if (_weights[index] < 1e-3f) _weights[index] = 0;
            _face.Set(_shapes[index], _weights[index]);
        }
    }

    /// <summary>Closes the mouth at once and gives the targets back to clips and expressions.</summary>
    public void Stop()
    {
        _open = 0;
        Array.Clear(_weights);
        foreach (var shape in _shapes) _face.Clear(shape);
    }

    private static string[] Known(MorphTargets face)
    {
        foreach (var prefix in Prefixes)
            if (face.Names.Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray() is { Length: > 0 } found) return found;
        foreach (var names in KnownNames)
        {
            var found = names.Select(name => face.Names.FirstOrDefault(target => target.Equals(name, StringComparison.OrdinalIgnoreCase))).OfType<string>().ToArray();
            if (found.Length == names.Length) return found;
        }
        throw new ArgumentException("The face has no mouth targets with known names. Pass their names.", nameof(face));
    }
}
