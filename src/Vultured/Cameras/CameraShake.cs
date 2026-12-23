using System.Numerics;

namespace Vultured;

/// <summary>One shake that is fading out. Keep it to change or stop it.</summary>
public sealed class CameraShake
{
    /// <summary>Clock time of the first frame that felt it.</summary>
    internal double? Start { get; set; }

    /// <summary>Where it comes from, or null for a shake that reaches every camera alike. Move it with what makes it.</summary>
    public Vector3? Position { get; set; }

    /// <summary>How strong it began: 1 is the strongest shake the scene allows. It fades to nothing over <see cref="Seconds"/>.</summary>
    public float Strength { get; set; }

    public float Seconds { get; internal init; }

    /// <summary>Metres within which it is felt in full.</summary>
    public float InnerRadius { get; internal init; }

    /// <summary>Metres beyond which it is not felt.</summary>
    public float Radius { get; internal init; }

    public void Stop() => Strength = 0;

    /// <summary>What a camera at <paramref name="listener"/> feels at <paramref name="now"/>.</summary>
    internal float At(double now, Vector3 listener)
    {
        var fade = 1 - (float)((now - (Start ??= now)) / Seconds);
        if (fade <= 0) return 0;
        if (Position is not { } position) return Strength * fade;
        var distance = Vector3.Distance(position, listener);
        return distance <= InnerRadius ? Strength * fade
            : distance >= Radius ? 0 : Strength * fade * (Radius - distance) / (Radius - InnerRadius);
    }
}

/// <summary>The shakes of a session, which the scenes of one game share as they share one picture.</summary>
internal sealed class CameraShakes
{
    private readonly List<CameraShake> _active = [];

    public int Count => _active.Count;

    public CameraShake Add(Vector3? position, float strength, float innerRadius, float radius, float seconds)
    {
        if (!(strength >= 0) || !float.IsFinite(strength)) throw new ArgumentOutOfRangeException(nameof(strength), strength, "A shake needs a strength of zero or more.");
        if (!(seconds > 0) || !float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "A shake needs a positive length.");
        if (position is { } at && !float.IsFinite(at.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(position), at, "A shake needs a finite position.");
        if (!(innerRadius >= 0) || !(radius >= innerRadius) || !float.IsFinite(radius)) throw new ArgumentOutOfRangeException(nameof(radius), radius, "A shake needs a finite radius no smaller than its inner radius.");
        var shake = new CameraShake { Position = position, Strength = strength, InnerRadius = innerRadius, Radius = radius, Seconds = seconds };
        _active.Add(shake);
        return shake;
    }

    /// <summary>The trauma at a point, from 0 to 1. Shakes that have faded are dropped.</summary>
    public float At(double now, Vector3 listener)
    {
        if (_active.Count == 0) return 0;
        var sum = 0f;
        foreach (var shake in _active) sum += shake.At(now, listener);
        _active.RemoveAll(shake => shake.Strength <= 0 || now - shake.Start >= shake.Seconds);
        return Math.Clamp(sum, 0, 1);
    }

    /// <summary>
    /// The smooth wander of one channel, within -1 and 1: gradient noise with a zero at each whole <paramref name="t"/>.
    /// </summary>
    public static float Noise(int channel, double t)
    {
        var cell = Math.Floor(t);
        var x = (float)(t - cell);
        var ease = x * x * x * (x * (x * 6 - 15) + 10);
        return Math.Clamp(2 * float.Lerp(Slope(cell) * x, Slope(cell + 1) * (x - 1), ease), -1, 1);

        float Slope(double at)
        {
            var hash = (uint)(long)at * 0x9E3779B1u ^ (uint)channel * 0x85EBCA77u;
            hash = (hash ^ hash >> 15) * 0xC2B2AE3Du;
            hash ^= hash >> 13;
            return (hash & 0xFFFF) / 32767.5f - 1;
        }
    }
}

/// <summary>
/// The Camera shake source component: what an explosion or a heavy landing at this node does to the cameras around.
/// Scripts set it off with <c>App.GetShakeSource(node).Emit()</c>.
/// </summary>
public sealed record CameraShakeSourceSettings
{
    /// <summary>1 is the strongest shake the scene allows; cameras feel the square of it, so 0.5 is a quarter as strong.</summary>
    public float Strength { get; init; } = 0.6f;
    /// <summary>Metres within which cameras feel it in full.</summary>
    public float InnerRadius { get; init; } = 3;
    /// <summary>Metres beyond which no camera feels it.</summary>
    public float Radius { get; init; } = 25;
    /// <summary>Seconds it takes to fade.</summary>
    public float Seconds { get; init; } = 0.6f;
    /// <summary>Shakes by itself each time the node appears: when the scene starts, when it is spawned and when it is shown. For explosion prefabs.</summary>
    public bool OnAppear { get; init; }

    /// <exception cref="ArgumentException">A value is out of range; the message says which.</exception>
    public void Validate()
    {
        if (!(Strength >= 0) || !float.IsFinite(Strength)) throw new ArgumentException("Strength must be zero or positive.");
        if (!(InnerRadius >= 0) || !(Radius >= InnerRadius) || !float.IsFinite(Radius)) throw new ArgumentException("The radius must be at least the inner radius.");
        if (!(Seconds > 0) || !float.IsFinite(Seconds)) throw new ArgumentException("A shake needs a positive length.");
    }
}

/// <summary>The runtime half of the Camera shake source component, from <c>App.GetShakeSource(node)</c>.</summary>
public sealed class CameraShakeSource
{
    internal CameraShakeSource(Node node) => Node = node;

    public Node Node { get; }

    /// <summary>The component's settings on the node. Assigning replaces them, as editing the component does.</summary>
    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public CameraShakeSourceSettings Settings
    {
        get => Node.Components?.CameraShakeSource ?? new();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            Node.Components = (Node.Components ?? new()) with { CameraShakeSource = value };
        }
    }

    internal CameraShakes? Shakes { get; set; }
    internal long Seen { get; set; } = -1;

    /// <summary>Shakes the cameras around the node once.</summary>
    /// <param name="scale">Multiplies the strength, for example by how hard something landed.</param>
    public CameraShake Emit(float scale = 1)
    {
        var settings = Settings;
        return (Shakes ?? throw new InvalidOperationException("The node is not in a running scene."))
            .Add(Node.WorldMatrix.Translation, settings.Strength * scale, settings.InnerRadius, settings.Radius, settings.Seconds);
    }
}
