using System.Numerics;

namespace Vultured;

public enum AcousticZoneShape { Box, Sphere }

/// <summary>
/// The Acoustic zone component: a volume that gives the sounds of the world reverberation and a low-pass while the
/// listener is inside. Sounds without a position, such as music and interface sounds, stay as they are. Scripts read it
/// back with <c>App.GetAcousticZone(node)</c>.
/// </summary>
public sealed record AcousticZoneSettings
{
    public AcousticZoneShape Shape { get; init; }
    /// <summary>Edge lengths of the box in node units.</summary>
    public Vector3 Size { get; init; } = new(8, 4, 8);
    /// <summary>Radius of the sphere in node units.</summary>
    public float Radius { get; init; } = 5;
    /// <summary>Metres inside the border over which the zone takes effect.</summary>
    public float Blend { get; init; } = 1;
    /// <summary>Of the zones around the listener, those with a higher priority cover the others.</summary>
    public int Priority { get; init; }
    /// <inheritdoc cref="AudioReverbSettings.Mix"/>
    public float ReverbMix { get; init; } = 0.4f;
    /// <inheritdoc cref="AudioReverbSettings.Decay"/>
    public float ReverbDecay { get; init; } = 1.8f;
    /// <inheritdoc cref="AudioReverbSettings.Damping"/>
    public float ReverbDamping { get; init; } = 0.4f;
    /// <summary>Cuts what lies above this frequency in Hz, as under water. 0 is off.</summary>
    public float LowPass { get; init; }

    public void Validate()
    {
        if (!Enum.IsDefined(Shape)) throw new ArgumentException("Choose a valid acoustic zone shape.");
        if (!float.IsFinite(Size.LengthSquared()) || Size.X <= 0 || Size.Y <= 0 || Size.Z <= 0)
            throw new ArgumentException("The acoustic zone box needs a positive size on every axis.");
        if (!float.IsFinite(Radius) || Radius <= 0) throw new ArgumentException("The acoustic zone radius must be positive.");
        if (!float.IsFinite(Blend) || Blend < 0) throw new ArgumentException("The acoustic zone blend distance must not be negative.");
        Reverb.Validate();
        AudioBusSettings.CheckCutoff(LowPass, "The acoustic zone low-pass cutoff");
    }

    private AudioReverbSettings Reverb => new() { Mix = ReverbMix, Decay = ReverbDecay, Damping = ReverbDamping };
}

/// <summary>The runtime half of the Acoustic zone component, from <c>App.GetAcousticZone(node)</c>.</summary>
public sealed class AcousticZone
{
    private AcousticZoneSettings? _checked;
    private bool _valid;

    internal AcousticZone(Node node) => Node = node;

    public Node Node { get; }

    /// <summary>The component's settings on the node. Assigning replaces them, as editing the component does.</summary>
    public AcousticZoneSettings Settings
    {
        get => Node.Components?.AcousticZone ?? _checked ?? new();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            Node.Components = (Node.Components ?? new()) with { AcousticZone = value };
        }
    }

    /// <summary>How much of the zone a listener at a world position hears: 0 outside, 1 beyond the blend distance inside.</summary>
    public float WeightAt(Vector3 position)
    {
        var settings = Settings;
        if (!IsValid(settings) || !Matrix4x4.Invert(Node.WorldMatrix, out var inverse)) return 0;
        var local = Vector3.Transform(position, inverse);
        var world = Node.WorldMatrix;
        var scale = new Vector3(Vector3.TransformNormal(Vector3.UnitX, world).Length(), Vector3.TransformNormal(Vector3.UnitY, world).Length(),
            Vector3.TransformNormal(Vector3.UnitZ, world).Length());
        float inside;
        if (settings.Shape == AcousticZoneShape.Box)
        {
            var depth = (settings.Size * 0.5f - Vector3.Abs(local)) * scale;
            inside = MathF.Min(depth.X, MathF.Min(depth.Y, depth.Z));
        }
        else inside = (settings.Radius - local.Length()) * MathF.Min(scale.X, MathF.Min(scale.Y, scale.Z));
        return inside <= 0 ? 0 : settings.Blend <= 0 ? 1 : MathF.Min(inside / settings.Blend, 1);
    }

    private bool IsValid(AcousticZoneSettings settings)
    {
        if (ReferenceEquals(settings, _checked)) return _valid;
        _checked = settings;
        try
        {
            settings.Validate();
            return _valid = true;
        }
        catch (ArgumentException error)
        {
            Log.Write(LogLevel.Warning, $"Acoustic zone on '{Node.Name}': {error.Message}", new(LogTopic.Game, Node));
            return _valid = false;
        }
    }

    /// <summary>Adds the zones of the visible nodes under <paramref name="node"/>, those with a higher priority last.</summary>
    internal static void Collect(Node node, List<AcousticZone> zones)
    {
        if (!node.Visible) return;
        if (node.Runtime.AcousticZone is { } zone)
        {
            var index = zones.Count;
            while (index > 0 && zones[index - 1].Settings.Priority > zone.Settings.Priority) index--;
            zones.Insert(index, zone);
        }
        foreach (var child in node.Children) Collect(child, zones);
    }
}

/// <summary>What the acoustic zones around the listener add up to.</summary>
/// <param name="ReverbMix">0 in the open.</param>
/// <param name="LowPass">In Hz; 0 is off.</param>
public readonly record struct AcousticSurroundings(float ReverbMix, float ReverbDecay, float ReverbDamping, float LowPass)
{
    /// <summary>Each zone covers those before it in the list, as far as the listener is inside.</summary>
    internal static AcousticSurroundings At(Vector3 position, List<AcousticZone> zones)
    {
        var result = default(AcousticSurroundings);
        foreach (var zone in zones)
        {
            var weight = zone.WeightAt(position);
            if (weight <= 0) continue;
            var settings = zone.Settings;
            // The character of a room is its own from the first echo; only the loudness fades in from the open.
            var share = result.ReverbMix <= 0 ? 1 : weight;
            result = new(float.Lerp(result.ReverbMix, settings.ReverbMix, weight), float.Lerp(result.ReverbDecay, settings.ReverbDecay, share),
                float.Lerp(result.ReverbDamping, settings.ReverbDamping, share), AudioFilter.LerpLowPass(result.LowPass, settings.LowPass, weight));
        }
        return result;
    }
}
