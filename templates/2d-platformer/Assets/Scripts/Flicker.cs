using Vultured;

namespace Scripts;

/// <summary>Makes the Light 2D of its node burn unevenly, like a flame.</summary>
public sealed class Flicker : Behaviour
{
    [Range(0, 1), Tooltip("Largest change of the light's intensity.")]
    public float Amount = 0.12f;
    [Range(0.1, 20)] public float Speed = 7;

    private Light2D _light = null!;
    private float _intensity;

    public override void Start()
    {
        _light = App.GetLight2D(Node) ?? throw new InvalidOperationException("Flicker needs a Light 2D on its node.");
        _intensity = _light.Settings.Intensity;
    }

    public void TurnOn() => _light.Settings = _light.Settings with { Enabled = true };

    public override void Update(Time time)
    {
        // Two waves that never meet look irregular. The position keeps two lamps from burning alike.
        var phase = (float)time.Total * Speed + Node.WorldMatrix.Translation.X;
        var flame = 0.6f * MathF.Sin(phase) + 0.4f * MathF.Sin(phase * 2.7f);
        _light.Settings = _light.Settings with { Intensity = _intensity * (1 + Amount * flame) };
    }
}
