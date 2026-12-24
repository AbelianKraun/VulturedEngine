using System.Numerics;

namespace Vultured;

/// <summary>
/// The runtime half of the Wind zone component, from <c>App.GetWindZone(node)</c>. It exists while the node has
/// <see cref="NodeComponents.WindZone"/> settings and follows them and the node transform.
/// </summary>
public sealed class WindZone
{
    private WindZoneSettings? _checked;
    private WindZoneSettings _current = new();
    private bool _valid;
    private Matrix4x4 _world;
    private float _gustPhase, _eddyPhase;
    private WindSource _source;

    internal WindZone(Node node) => Node = node;

    public Node Node { get; }

    /// <summary>The component's settings on the node. Assigning replaces them, as editing the component does.</summary>
    public WindZoneSettings Settings
    {
        get => Node.Components?.WindZone ?? _current;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            Node.Components = (Node.Components ?? new()) with { WindZone = value };
        }
    }

    /// <summary>The share of the strength that blows at a world position, as the node and its settings are now: 0 outside the zone.</summary>
    public float WeightAt(Vector3 position) => Refresh() ? WindMath.Weight(_source, position) : 0;

    /// <summary>The air this zone alone moves at a world position, in m/s.</summary>
    public Vector3 At(Vector3 position) => Refresh() ? WindMath.Velocity(_source, position) : Vector3.Zero;

    internal WindSource Source => _source;
    internal uint LayerMask => _current.LayerMask;

    /// <summary>Radius around the node that encloses the zone.</summary>
    internal float Reach { get; private set; }

    /// <summary>Half the size of the box around the volume, in node units.</summary>
    internal Vector3 Half { get; private set; }

    internal void Advance(float seconds)
    {
        _gustPhase = WindMath.AdvanceGust(_gustPhase, _current.GustFrequency, seconds);
        _eddyPhase = WindMath.AdvanceEddies(_eddyPhase, seconds);
    }

    /// <summary>Follows the node. False when the settings or the transform make no zone.</summary>
    internal bool Refresh()
    {
        if (Node.Components?.WindZone is not { } settings) return false;
        var changed = !ReferenceEquals(settings, _checked);
        if (changed)
        {
            _checked = settings;
            try
            {
                settings.Validate();
                (_current, _valid) = (settings, true);
            }
            catch (ArgumentException error)
            {
                _valid = false;
                Log.Warning($"Wind zone on '{Node.Name}': {error.Message}");
            }
        }
        if (!_valid) return false;
        var world = Node.WorldMatrix;
        if (changed || world != _world)
        {
            _world = world;
            // A node scaled to nothing has no zone.
            if (!Matrix4x4.Invert(world, out var inverse))
            {
                (_source, Reach, _checked) = (default, 0, null);
                return false;
            }
            var half = Half = settings.Mode switch
            {
                WindZoneMode.Directional => settings.Size * 0.5f,
                WindZoneMode.Radial => new(settings.Radius),
                _ => new(settings.Radius, settings.Height * 0.5f, settings.Radius),
            };
            Reach = Vector3.TransformNormal(Vector3.UnitX, world).Length() * half.X + Vector3.TransformNormal(Vector3.UnitY, world).Length() * half.Y
                + Vector3.TransformNormal(Vector3.UnitZ, world).Length() * half.Z;
            var flow = Vector3.Normalize(Vector3.TransformNormal(settings.Mode == WindZoneMode.Vortex ? Vector3.UnitY : settings.Direction, world));
            _source = new(
                new Vector4(inverse.M11, inverse.M21, inverse.M31, inverse.M41) / half.X,
                new Vector4(inverse.M12, inverse.M22, inverse.M32, inverse.M42) / half.Y,
                new Vector4(inverse.M13, inverse.M23, inverse.M33, inverse.M43) / half.Z,
                new(flow, (float)settings.Mode), new(world.Translation, settings.Falloff),
                new(settings.Strength, settings.Lift, settings.Pull, settings.Turbulence), default);
        }
        _source = _source with { Gusts = new(settings.Gustiness, _gustPhase, _eddyPhase, 0) };
        return true;
    }
}
