using System.Numerics;
using Vultured.Animation;

namespace Vultured;

/// <summary>
/// The runtime half of the Force zone component, from <c>App.GetForceZone(node)</c>. It exists while the node has
/// <see cref="NodeComponents.ForceZone"/> settings and follows them and the node transform.
/// </summary>
public sealed class ForceZone
{
    // Contacts of a box resting on a belt lie on the surface, which may be exactly the zone's face.
    private const float EdgeTolerance = 1 + 1e-3f;

    private ForceZoneSettings? _checked;
    private bool _valid;
    private Matrix4x4 _world;
    private Matrix4x4 _inverse;
    private AnimationCurve? _falloff;

    internal ForceZone(Node node) => Node = node;

    public Node Node { get; }

    /// <summary>The component's settings on the node. Assigning replaces them, as editing the component does.</summary>
    public ForceZoneSettings Settings
    {
        get => Node.Components?.ForceZone ?? Current;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            Node.Components = (Node.Components ?? new()) with { ForceZone = value };
        }
    }

    /// <summary>
    /// The share of the strength that acts at a world position: 0 outside the zone, and inside it what the falloff
    /// curve gives, or 1 without one.
    /// </summary>
    public float WeightAt(Vector3 position) => Refresh() ? Weight(position) : 0;

    internal ForceZoneSettings Current { get; private set; } = new();

    /// <summary>The wind of the zone's scene, for <see cref="ForceZoneSettings.FollowWind"/>.</summary>
    internal IWind? Wind { get; set; }

    /// <summary>World direction of wind, gravity and conveyors.</summary>
    internal Vector3 Direction { get; private set; }

    /// <summary>Changes when the settings or the placement do, so that sleeping bodies learn about it.</summary>
    internal int Version { get; private set; }

    /// <summary>Radius around the node that encloses the zone.</summary>
    internal float Reach { get; private set; }

    internal Vector3 Center => _world.Translation;

    /// <summary>Follows the node. False when the settings or the transform make no zone.</summary>
    internal bool Refresh()
    {
        if (Node.Components?.ForceZone is not { } settings) return false;
        var changed = !ReferenceEquals(settings, _checked);
        if (changed)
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
                Log.Warning($"Force zone on '{Node.Name}': {error.Message}");
            }
            if (_valid)
            {
                Current = settings;
                _falloff = settings.Falloff.Length > 0 ? new(settings.Falloff) : null;
                // The first evaluation computes the slopes; the contact threads then only read.
                _falloff?.Evaluate(0);
            }
        }
        if (!_valid) return false;
        var world = Node.WorldMatrix;
        if (!changed && world == _world) return true;
        // A node scaled to nothing has no zone. Its next placement, even the one before, counts as a change.
        _world = Matrix4x4.Invert(world, out _inverse) ? world : default;
        if (_world == default) return false;
        Direction = Vector3.Normalize(Vector3.TransformNormal(settings.Direction, world));
        var half = Half(settings);
        Reach = Vector3.TransformNormal(Vector3.UnitX, world).Length() * half.X + Vector3.TransformNormal(Vector3.UnitY, world).Length() * half.Y
            + Vector3.TransformNormal(Vector3.UnitZ, world).Length() * half.Z;
        Version++;
        return true;
    }

    private static Vector3 Half(ForceZoneSettings settings) => settings.Shape switch
    {
        ForceZoneShape.Box => settings.Size * 0.5f,
        ForceZoneShape.Sphere => new(settings.Radius),
        _ => new(settings.Radius, MathF.Max(settings.Radius, settings.Height * 0.5f), settings.Radius),
    };

    /// <summary>The point the zone's radial push starts from: the centre, or the nearest point of a capsule's axis.</summary>
    private Vector3 Core(Vector3 position)
    {
        if (Current.Shape != ForceZoneShape.Capsule) return _world.Translation;
        return Vector3.Transform(Axis(Vector3.Transform(position, _inverse)), _world);
    }

    private Vector3 Axis(Vector3 local)
    {
        var straight = MathF.Max(0, Current.Height * 0.5f - Current.Radius);
        return new(0, Math.Clamp(local.Y, -straight, straight), 0);
    }

    internal float Weight(Vector3 position)
    {
        var local = Vector3.Transform(position, _inverse);
        float distance;
        if (Current.Shape == ForceZoneShape.Box)
        {
            var share = Vector3.Abs(local) / (Current.Size * 0.5f);
            distance = MathF.Max(share.X, MathF.Max(share.Y, share.Z));
        }
        else distance = (Current.Shape == ForceZoneShape.Capsule ? local - Axis(local) : local).Length() / Current.Radius;
        if (!(distance <= EdgeTolerance)) return 0;
        return _falloff?.Evaluate(MathF.Min(distance, 1)) ?? 1;
    }

    /// <summary>Direction from the centre to a position; straight up at the centre itself.</summary>
    internal Vector3 Outward(Vector3 position) => ForceZones.Away(Core(position), position);
}

/// <summary>What a zone may act on; each kind has its own switch in the settings.</summary>
internal enum ZoneTarget { Body, Character, Particle }

/// <summary>What a step of the zones does to something: the change of its velocity, and the rate at which drag slows it.</summary>
internal readonly record struct ZonePush(Vector3 Change, float Damping);

/// <summary>The force zones of a scene that are visible and valid, and the push they give together.</summary>
internal sealed class ForceZones
{
    private readonly List<ForceZone> _items = [];

    internal IReadOnlyList<ForceZone> Items => _items;

    internal bool AffectParticles { get; private set; }

    internal void Refresh(Node root, IWind? wind = null)
    {
        _items.Clear();
        AffectParticles = false;
        Visit(root);

        void Visit(Node node)
        {
            if (!node.Visible) return;
            if (node.Runtime.ForceZone is { } zone && zone.Refresh())
            {
                zone.Wind = wind;
                _items.Add(zone);
                AffectParticles |= zone.Current.AffectParticles;
            }
            foreach (var child in node.Children) Visit(child);
        }
    }

    /// <summary>
    /// The velocity <paramref name="zones"/> give in one step to something at <paramref name="position"/>, on top of the
    /// <paramref name="gravity"/> it already gets, times <paramref name="gravityScale"/>. Conveyors act through contacts instead, see <see cref="Belt"/>.
    /// </summary>
    /// <param name="layer">The layer bit of a body.</param>
    /// <param name="windLayers">The layers of its node, for the Wind zones that a zone which follows the wind passes on.</param>
    internal static ZonePush Push(IReadOnlyList<ForceZone> zones, ZoneTarget target, Vector3 position,
        Vector3 velocity, Vector3 gravity, float seconds, float gravityScale = 1, uint layer = 0, uint windLayers = uint.MaxValue)
    {
        var pull = gravity;
        var change = Vector3.Zero;
        var damping = 0f;
        for (var index = 0; index < zones.Count; index++)
        {
            var zone = zones[index];
            var settings = zone.Current;
            if (settings.Mode == ForceZoneMode.Conveyor || !Affects(settings, target, layer)) continue;
            var weight = zone.Weight(position);
            if (weight == 0) continue;
            switch (settings.Mode)
            {
                case ForceZoneMode.Wind when settings.FollowWind: Follow(zone.Wind?.At(position, windLayers) ?? Vector3.Zero); break;
                case ForceZoneMode.Wind: Accelerate(zone.Direction, settings.MaxSpeed); break;
                case ForceZoneMode.Radial: Accelerate(zone.Outward(position), settings.MaxSpeed); break;
                case ForceZoneMode.Gravity: Pull(zone.Direction); break;
                case ForceZoneMode.GravityWell: Pull(-zone.Outward(position)); break;
                case ForceZoneMode.Drag: damping += MathF.Max(0, settings.Strength * weight); break;
            }

            void Pull(Vector3 direction) => pull = Vector3.Lerp(pull, direction * settings.Strength, Math.Clamp(weight, 0, 1));

            void Follow(Vector3 wind)
            {
                var speed = wind.Length();
                if (speed < 1e-3f) return;
                Accelerate(wind / speed, settings.MaxSpeed > 0 ? MathF.Min(settings.MaxSpeed, speed) : speed);
            }

            void Accelerate(Vector3 direction, float maxSpeed)
            {
                var push = settings.Strength * weight * seconds;
                if (push < 0) (push, direction) = (-push, -direction);
                if (maxSpeed > 0)
                    push = Math.Clamp(maxSpeed - Vector3.Dot(velocity + change, direction), 0, push);
                change += direction * push;
            }
        }
        change += (pull - gravity) * (gravityScale * seconds);
        if (damping > 0) change -= velocity * Slowed(damping, seconds);
        return new(change, damping);
    }

    private static bool Affects(ForceZoneSettings settings, ZoneTarget target, uint layer) => target switch
    {
        ZoneTarget.Body => settings.AffectBodies && (settings.LayerMask & layer) != 0,
        ZoneTarget.Character => settings.AffectCharacters,
        _ => settings.AffectParticles,
    };

    /// <summary>The direction from one point to another; straight up when they are the same.</summary>
    internal static Vector3 Away(Vector3 from, Vector3 to) =>
        (to - from) is var way && way.LengthSquared() > 1e-10f ? Vector3.Normalize(way) : Vector3.UnitY;

    /// <summary>Share of speed lost in <paramref name="seconds"/> at a rate per second.</summary>
    internal static float Slowed(float rate, float seconds) => 1 - MathF.Exp(-rate * seconds);

    /// <summary>The velocity of the conveyors at a point of a surface.</summary>
    internal static Vector3 Belt(IReadOnlyList<ForceZone> zones, ZoneTarget target, Vector3 point, uint layer = 0)
    {
        var velocity = Vector3.Zero;
        for (var index = 0; index < zones.Count; index++)
            if (zones[index] is { Current.Mode: ForceZoneMode.Conveyor } zone && Affects(zone.Current, target, layer))
                velocity += zone.Direction * (zone.Current.Strength * zone.Weight(point));
        return velocity;
    }
}

/// <summary>
/// What force zones, explosions and scripts do to a character, which has no mass or friction of its own. The desktop and
/// the browser controllers share it.
/// </summary>
internal sealed class CharacterDrift
{
    // Kilograms an explosion's impulse moves when it hits a character.
    private const float Mass = 70;
    // How fast walking wins speed back on the ground, per second. Drag of the same rate halves the walking speed.
    private const float Footing = 4;

    private Vector3 _velocity;
    private Vector3 _pending;

    internal void Push(Vector3 velocityChange)
    {
        if (!float.IsFinite(velocityChange.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(velocityChange));
        _pending += velocityChange;
    }

    /// <summary>The velocity change an explosion at <paramref name="from"/> gives a character whose middle is at <paramref name="to"/>.</summary>
    internal static Vector3 Knockback(Vector3 from, Vector3 to, float impulse) => ForceZones.Away(from, to) * (impulse / Mass);

    internal void Reset() => _velocity = _pending = Vector3.Zero;

    /// <summary>Takes out of the drift what an obstacle stopped, so a character held against a wall does not store the wind's speed.</summary>
    /// <param name="asked">The velocity of the last move.</param>
    /// <param name="made">The velocity it had in the end.</param>
    internal void Hold(Vector3 asked, Vector3 made)
    {
        var lost = (asked - made) with { Y = 0 };
        var speed = lost.Length();
        if (speed < 1e-3f) return;
        lost /= speed;
        _velocity -= lost * Math.Clamp(Vector3.Dot(_velocity, lost), 0, speed);
    }

    /// <returns>
    /// The horizontal velocity to add to the walking one, the change of the vertical speed on top of the world's gravity,
    /// and the share of the walking speed that drag leaves.
    /// </returns>
    internal (Vector3 Drift, float Rise, float Stride) Step(IReadOnlyList<ForceZone> zones, Vector3 foot, float height,
        float verticalSpeed, float gravity, float seconds, bool grounded, uint layers = uint.MaxValue)
    {
        var push = new ZonePush();
        var belt = Vector3.Zero;
        if (zones.Count > 0)
        {
            push = ForceZones.Push(zones, ZoneTarget.Character, foot + Vector3.UnitY * (height * 0.5f), _velocity with { Y = verticalSpeed },
                new Vector3(0, gravity, 0), seconds, windLayers: layers);
            if (grounded) belt = ForceZones.Belt(zones, ZoneTarget.Character, foot) with { Y = 0 };
        }
        var change = push.Change + _pending;
        _pending = Vector3.Zero;
        _velocity += change with { Y = 0 };
        if (grounded) _velocity *= 1 - ForceZones.Slowed(Footing, seconds);
        if (_velocity.LengthSquared() < 1e-6f) _velocity = Vector3.Zero;
        return (_velocity + belt, change.Y, Footing / (Footing + push.Damping));
    }
}
