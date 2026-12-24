using System.Numerics;

namespace Vultured;

/// <summary>
/// Turns the way of characters into footprints: where the feet of an animated character with Foot placement come down, else
/// left and right in turn every <see cref="GroundMarkSettings.Stride"/>.
/// </summary>
internal sealed class GroundMarkWalkers(SceneGroundMarks marks, AppServices app)
{
    // How far the sole may be above the floor of the animation and still stand.
    private const float Lifted = 0.045f;
    private const float Teleport = 3;

    private sealed class Walker
    {
        public Vector3 Position, Forward;
        public bool Started, Grounded, Right, Seen;
        public float Travelled;
        public FootPlacement? Placement;
        public long PlacementAt = -1;
        public (bool Down, Vector3 Printed)[] Feet = [];
    }

    private readonly Dictionary<object, Walker> _walkers = [];

    public void Follow(object key, Node? node, Vector3 feet, bool grounded)
    {
        if (!_walkers.TryGetValue(key, out var walker)) _walkers.Add(key, walker = new());
        walker.Seen = true;
        var way = feet - walker.Position;
        way.Y = 0;
        var length = way.Length();
        if (!walker.Started || length > Teleport)
        {
            walker.Forward = node is null ? -Vector3.UnitZ : Level(Vector3.TransformNormal(-Vector3.UnitZ, node.WorldMatrix));
            (walker.Started, walker.Grounded, walker.Travelled, walker.Position) = (true, false, 0, feet);
            (length, way) = (0, default);
        }
        if (length > 0.001f) walker.Forward = way / length;
        var from = walker.Position;
        walker.Position = feet;
        var landed = grounded && !walker.Grounded;
        walker.Grounded = grounded;
        if (!grounded) return;

        if (Placement(walker, node) is { } placement)
        {
            Step(walker, placement);
            return;
        }
        var settings = marks.ActiveSettings;
        if (landed)
        {
            walker.Travelled = 0;
            Print(walker, feet + Side(walker, settings, right: false));
            Print(walker, feet + Side(walker, settings, right: true));
            return;
        }
        walker.Travelled += length;
        while (walker.Travelled >= settings.Stride)
        {
            walker.Travelled -= settings.Stride;
            var at = length > 0 ? Vector3.Lerp(feet, from, Math.Clamp(walker.Travelled / length, 0, 1)) : feet;
            Print(walker, at + Side(walker, settings, walker.Right));
            walker.Right = !walker.Right;
        }
    }

    /// <summary>Forgets who is gone.</summary>
    public void EndFrame()
    {
        foreach (var (key, walker) in _walkers)
        {
            if (!walker.Seen) _walkers.Remove(key);
            walker.Seen = false;
        }
    }

    private void Step(Walker walker, FootPlacement placement)
    {
        var contacts = placement.Contacts;
        if (walker.Feet.Length != contacts.Length) walker.Feet = new (bool, Vector3)[contacts.Length];
        var length = marks.ActiveSettings.FootLength;
        for (var index = 0; index < contacts.Length; index++)
        {
            var (position, lift, hit) = contacts[index];
            ref var foot = ref walker.Feet[index];
            var down = hit && lift < Lifted;
            // The bone is the ankle: the sole reaches further to the front.
            var sole = position + walker.Forward * (0.2f * length);
            if (down && (!foot.Down || Vector3.Distance(sole, foot.Printed) > 0.6f * length))
            {
                Print(walker, sole);
                foot.Printed = sole;
            }
            foot.Down = down;
        }
    }

    private void Print(Walker walker, Vector3 position)
    {
        var settings = marks.ActiveSettings;
        if (app.ProbeGroundMark(position + Vector3.UnitY * 0.3f, 0.8f) is not { } hit) return;
        var angle = MathF.Atan2(-walker.Forward.X, -walker.Forward.Z);
        marks.Press(new StampShape(new(position.X, position.Z), new(settings.FootWidth, settings.FootLength), angle, GroundStampShape.Foot, 1), hit);
    }

    private static Vector3 Side(Walker walker, GroundMarkSettings settings, bool right) =>
        new Vector3(-walker.Forward.Z, 0, walker.Forward.X) * ((right ? 0.9f : -0.9f) * settings.FootWidth);

    private FootPlacement? Placement(Walker walker, Node? node)
    {
        if (node is null) return null;
        // Nodes and animators change rarely.
        if (walker.PlacementAt != Node.Edits)
        {
            walker.PlacementAt = Node.Edits;
            walker.Placement = null;
            foreach (var (animated, animator) in app.Animators)
            {
                if (!ConstrainedPose.IsWithin(animated, node)) continue;
                foreach (var constraint in animator.Constraints)
                    if (constraint is FootPlacement found) walker.Placement = found;
            }
        }
        return walker.Placement is { Weight: > 0, Contacts.IsEmpty: false } placement ? placement : null;
    }

    private static Vector3 Level(Vector3 way)
    {
        way.Y = 0;
        return way.LengthSquared() > 1e-6f ? Vector3.Normalize(way) : -Vector3.UnitZ;
    }
}
