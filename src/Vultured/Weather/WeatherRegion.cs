using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

public enum WeatherRegionShape
{
    /// <summary>A box of <see cref="WeatherRegionSettings.Size"/>.</summary>
    Box,
    /// <summary>A sphere of <see cref="WeatherRegionSettings.Radius"/>.</summary>
    Sphere,
}

/// <summary>
/// The Weather region component: a place with a weather of its own while the scene has weather. Rain, snow, wet ground and
/// lying snow follow the region where they are; the sky, light, fog, wind, sounds and exposure blend by where the camera
/// is. Hide the node to switch the region off.
/// </summary>
public sealed record WeatherRegionSettings
{
    /// <summary>The asset key, registered name or preset name of a <see cref="WeatherProfile"/>.</summary>
    public string Profile { get; init; } = nameof(WeatherPreset.Rain);

    public WeatherRegionShape Shape { get; init; }

    /// <summary>Edge lengths of the box in node units.</summary>
    public Vector3 Size { get; init; } = new(100, 100, 100);

    /// <summary>Radius of the sphere in node units.</summary>
    public float Radius { get; init; } = 50;

    /// <summary>Metres outside the box or sphere over which the weather fades into the one around it.</summary>
    public float BlendDistance { get; init; } = 20;

    /// <summary>Regions blend in order of priority, the highest last. Those of one priority follow the hierarchy.</summary>
    public int Priority { get; init; }

    /// <summary>Strength of the whole region, from 0 (off) to 1.</summary>
    public float Weight { get; init; } = 1;

    /// <summary>Seconds a new <see cref="Profile"/> takes to come in while the game runs.</summary>
    public float TransitionSeconds { get; init; } = 5;

    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Profile)) throw new ArgumentException("A weather region needs a weather profile.");
        if (!Enum.IsDefined(Shape)) throw new ArgumentException("Choose a valid weather region shape.");
        if (!float.IsFinite(Size.LengthSquared()) || Size.X <= 0 || Size.Y <= 0 || Size.Z <= 0)
            throw new ArgumentException("The weather region box needs a positive size on every axis.");
        if (!float.IsFinite(Radius) || Radius <= 0) throw new ArgumentException("The weather region radius must be positive.");
        if (!float.IsFinite(BlendDistance) || BlendDistance < 0) throw new ArgumentException("The weather region blend distance cannot be negative.");
        if (!(Weight is >= 0 and <= 1)) throw new ArgumentException("The weather region weight goes from 0 to 1.");
        if (!float.IsFinite(TransitionSeconds) || TransitionSeconds < 0) throw new ArgumentException("The weather region transition cannot be negative.");
    }
}

/// <summary>
/// The runtime half of the Weather region component, from <c>App.GetWeatherRegion(node)</c>. It exists while the node has
/// <see cref="NodeComponents.WeatherRegion"/> settings and follows them and the node transform.
/// </summary>
public sealed class WeatherRegion
{
    private WeatherRegionSettings? _checked;
    private bool _valid;
    private WeatherBlend? _blend;

    internal WeatherRegion(Node node) => Node = node;

    public Node Node { get; }

    /// <summary>The component's settings on the node. Assign a changed copy to change the region; a new profile comes in over its transition.</summary>
    public WeatherRegionSettings Settings
    {
        get => Node.Components?.WeatherRegion ?? _checked ?? new();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            Node.Components = (Node.Components ?? new()) with { WeatherRegion = value };
        }
    }

    /// <summary>The weather inside the region now, or null before the scene's weather has found the profile.</summary>
    public WeatherState? Current => _blend?.State;

    /// <summary>How much the region counts at a world position: its weight inside the shape, falling linearly to 0 over the blend distance outside it.</summary>
    public float WeightAt(Vector3 position)
    {
        if (Refresh() is not { } settings) return 0;
        var distance = Distance(position);
        if (distance <= 0) return settings.Weight;
        return distance < settings.BlendDistance ? settings.Weight * (1 - distance / settings.BlendDistance) : 0;
    }

    internal WeatherBlend? Blend => _blend;

    /// <summary>Metres from the shape, 0 or less inside.</summary>
    internal float Distance(Vector3 position) => Refresh() is { } settings
        ? VolumeShape.Distance(Node.WorldMatrix, settings.Shape == WeatherRegionShape.Sphere, settings.Size, settings.Radius, position) : float.PositiveInfinity;

    /// <summary>The settings, or null when they are not valid, which logs once.</summary>
    internal WeatherRegionSettings? Refresh()
    {
        if (Node.Components?.WeatherRegion is not { } settings) return null;
        if (!ReferenceEquals(settings, _checked))
        {
            _checked = settings;
            try
            {
                settings.Validate();
                _valid = true;
            }
            catch (ArgumentException error)
            {
                _valid = false;
                Log.Write(LogLevel.Warning, $"Weather region on '{Node.Name}': {error.Message}", new(LogTopic.Game, Node));
            }
        }
        return _valid ? settings : null;
    }

    /// <summary>Follows the profile the settings name, and moves its change on. False while there is nothing to show.</summary>
    /// <param name="seconds">Null while the game does not run, which changes at once.</param>
    internal bool Follow(WeatherProfiles profiles, float? seconds)
    {
        if (Refresh() is not { Weight: > 0 } settings) return false;
        if (profiles.Get(settings.Profile) is { } profile && !ReferenceEquals(profile, _blend?.Target))
            _blend = _blend is not { } running ? new(profile)
                : running.Target.Key == profile.Key ? running.Toward(profile) : running.To(profile, seconds is null ? 0 : settings.TransitionSeconds);
        if (seconds is { } step) _blend = _blend?.Step(step);
        return _blend is not null;
    }
}

/// <summary>Distances to the box or sphere of a component that acts on a volume.</summary>
internal static class VolumeShape
{
    /// <summary>Metres from the shape, 0 or less inside. A node scaled to nothing has no inside.</summary>
    public static float Distance(in Matrix4x4 world, bool sphere, Vector3 size, float radius, Vector3 position)
    {
        var offset = position - world.Translation;
        var scale = Axes(in world, out var x, out var y, out var z);
        if (!(MathF.Min(scale.X, MathF.Min(scale.Y, scale.Z)) > 1e-6f)) return float.PositiveInfinity;
        if (sphere) return offset.Length() - radius * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z));
        var along = new Vector3(Vector3.Dot(offset, x), Vector3.Dot(offset, y), Vector3.Dot(offset, z)) / scale;
        return Vector3.Max(Vector3.Abs(along) - size * scale * 0.5f, Vector3.Zero).Length();
    }

    /// <summary>The axes of a node, which are as long as the scale it returns.</summary>
    public static Vector3 Axes(in Matrix4x4 world, out Vector3 x, out Vector3 y, out Vector3 z)
    {
        (x, y, z) = (new(world.M11, world.M12, world.M13), new(world.M21, world.M22, world.M23), new(world.M31, world.M32, world.M33));
        return new(x.Length(), y.Length(), z.Length());
    }
}

/// <summary>A weather region as the shaders read it. Layout of WeatherRegion in common.glsl (std140) and mesh.wgsl.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuWeatherRegion
{
    /// <summary>The region's axes, each with half its length in metres along it. A sphere has its radius along X and -1 along Y.</summary>
    public Vector4 AxisX, AxisY, AxisZ;
    /// <summary>Its centre and blend distance.</summary>
    public Vector4 Center;
    /// <summary>Rain, snow, wetness and snow cover.</summary>
    public Vector4 Amounts;
    /// <summary>Puddles and weight.</summary>
    public Vector4 Look;

    public static GpuWeatherRegion? Create(WeatherRegionSettings settings, in WeatherState state, in Matrix4x4 world)
    {
        var scale = VolumeShape.Axes(in world, out var x, out var y, out var z);
        if (!(MathF.Min(scale.X, MathF.Min(scale.Y, scale.Z)) > 1e-6f)) return null;
        var half = settings.Shape == WeatherRegionShape.Sphere
            ? new(settings.Radius * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)), -1, -1) : settings.Size * scale * 0.5f;
        return new()
        {
            AxisX = new(x / scale.X, half.X), AxisY = new(y / scale.Y, half.Y), AxisZ = new(z / scale.Z, half.Z),
            Center = new(world.Translation, settings.BlendDistance), Amounts = WeatherRendering.Intensities(state), Look = new(state.Puddles, settings.Weight, 0, 0),
        };
    }

    /// <summary>What weatherRegionWeight in common.glsl gives.</summary>
    public readonly float WeightAt(Vector3 position)
    {
        var offset = position - Center.AsVector3();
        var distance = AxisY.W < 0 ? offset.Length() - AxisX.W
            : Vector3.Max(Vector3.Abs(new(Vector3.Dot(offset, AxisX.AsVector3()), Vector3.Dot(offset, AxisY.AsVector3()), Vector3.Dot(offset, AxisZ.AsVector3())))
                - new Vector3(AxisX.W, AxisY.W, AxisZ.W), Vector3.Zero).Length();
        return distance <= 0 ? Look.Y : distance < Center.W ? Look.Y * (1 - distance / Center.W) : 0;
    }
}
