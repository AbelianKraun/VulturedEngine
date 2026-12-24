using System.Numerics;
using Vultured.Physics;

namespace Vultured;

/// <summary>
/// Pieces where no rigid bodies are simulated, as in the browser. Each part that comes off falls, bounces and slides over
/// the colliders below it and in its way, which rays find for it; the parts pass through each other and through what is
/// left of their object. Nothing hits a breakable object by itself here: scripts and <c>App.Explode</c> break it.
/// </summary>
internal sealed class LooseFragments(WebPhysics physics) : IFragmentWorld
{
    public IFragmentBody? BodyOf(Fragment whole) => new StandingBody(whole);

    public IFragmentBody Create(Fragment debris, float density) => new LooseBody(debris, density, physics);

    public void Remove(Fragment debris) { }

    public static void Step(SceneBreakables breakables, float seconds)
    {
        foreach (var debris in breakables.Debris) (debris.Body as LooseBody)?.Step(seconds);
    }

    /// <summary>Breaks what an explosion reaches and throws the pieces.</summary>
    /// <returns>How many parts it pushed.</returns>
    public static int Explode(SceneBreakables breakables, WebPhysics physics, Vector3 position, float radius, float impulse, uint layers, bool lineOfSight)
    {
        foreach (var target in breakables.Targets())
            if (Reach(target) is > 0) breakables.Blast(target, position, radius, impulse);
        var pushed = 0;
        foreach (var debris in breakables.Debris)
        {
            if (debris.Body is not LooseBody body || Reach(debris) is not (> 0 and var share)) continue;
            body.Push(ForceZones.Away(position, body.Pose.Position) * (impulse * share), body.Pose.Position);
            pushed++;
        }
        return pushed;

        float Reach(Fragment fragment)
        {
            if ((layers & PhysicsLayers.Bit(fragment.Owner.Node.Components?.Body?.Layer ?? 0)) == 0) return 0;
            var (nearest, distance) = (position, float.PositiveInfinity);
            foreach (var piece in fragment.Pieces)
            {
                var point = fragment.ToWorld(Vector3.Clamp(fragment.ToMesh(position), fragment.Data.Pieces[piece].Min, fragment.Data.Pieces[piece].Max));
                if (Vector3.Distance(point, position) is var away && away < distance) (nearest, distance) = (point, away);
            }
            return distance < radius && !(lineOfSight && physics.Covered(position, nearest)) ? 1 - distance / radius : 0;
        }
    }

    /// <summary>The object itself, which stays where its node is. A dynamic one breaks as it would on desktop.</summary>
    private sealed class StandingBody(Fragment whole) : IFragmentBody
    {
        private BodySettings? Settings => whole.Node.Components?.Body;
        public bool IsGone => false;
        public bool IsFree => Settings is { Motion: BodyMotion.Dynamic };
        public float Mass => Settings is not { } body ? 1 : body.Density > 0 ? body.Density * whole.Data.Pieces.Select((_, piece) => whole.VolumeOf(piece)).Sum() : body.Mass;
        public (Vector3, Quaternion) Pose => Matrix4x4.Decompose(whole.Node.WorldMatrix, out _, out var rotation, out var position)
            ? (position, rotation) : (whole.Node.WorldMatrix.Translation, Quaternion.Identity);
        public Vector3 Linear => default;
        public Vector3 Angular => default;
        public Vector3 VelocityAt(Vector3 point) => default;
        public void SetMotion(Vector3 linear, Vector3 angular) { }
        public void Push(Vector3 impulse, Vector3 point) { }
        public void Take(Fragment fragment, float density) { }
        public void Restore() { }
    }
}

/// <summary>A part that came off: a rigid body of its corners, with the inertia of a ball.</summary>
internal sealed class LooseBody : IFragmentBody
{
    private const float Gravity = 9.81f;
    private const int Corners = 24;
    private const float Slack = 0.01f;

    private readonly Fragment _debris;
    private readonly WebPhysics _physics;
    private readonly Vector3[] _corners;
    private readonly float _reach;
    private readonly float _inertia;
    private readonly float _friction, _bounce, _gravity;
    private readonly List<(Vector3 Point, Vector3 Normal)> _planes = [];
    private float _still;

    public LooseBody(Fragment debris, float density, WebPhysics physics)
    {
        (_debris, _physics) = (debris, physics);
        var all = debris.Pieces.SelectMany(piece => debris.HullOf(piece).Vertices).Select(static vertex => vertex.Position).ToArray();
        // The corners furthest out in directions spread over a ball are enough to lie on.
        var chosen = new HashSet<Vector3>();
        for (var index = 0; index < Corners; index++)
        {
            var y = 1 - 2 * (index + 0.5f) / Corners;
            var (turn, flat) = (index * 2.399963f, MathF.Sqrt(1 - y * y));
            var direction = new Vector3(MathF.Cos(turn) * flat, y, MathF.Sin(turn) * flat);
            chosen.Add(all.MaxBy(corner => Vector3.Dot(corner, direction)));
        }
        _corners = [.. chosen];
        _reach = _corners.Max(static corner => corner.Length());
        Mass = MathF.Max(1e-3f, density * debris.Pieces.Sum(debris.VolumeOf));
        _inertia = 0.4f * Mass * MathF.Max(1e-6f, _corners.Average(static corner => corner.LengthSquared()));
        var body = debris.Owner.Node.Components?.Body ?? new();
        (_friction, _bounce, _gravity) = (body.DynamicFriction, MathF.Min(0.9f, body.Restitution), Gravity * body.GravityScale);
    }

    public bool IsGone => false;
    public bool IsFree => true;
    public float Mass { get; }
    public (Vector3 Position, Quaternion Rotation) Pose => (_debris.Node.Transform.Position, _debris.Node.Transform.Rotation);
    public Vector3 Linear { get; private set; }
    public Vector3 Angular { get; private set; }
    public bool IsAsleep => _still > 0.5f;

    public Vector3 VelocityAt(Vector3 point) => Linear + Vector3.Cross(Angular, point - Pose.Position);
    public void SetMotion(Vector3 linear, Vector3 angular) => (Linear, Angular, _still) = (linear, angular, 0);
    public void Take(Fragment fragment, float density) { }
    public void Restore() { }

    public void Push(Vector3 impulse, Vector3 point)
    {
        Linear += impulse / Mass;
        Angular += Vector3.Cross(point - Pose.Position, impulse) / _inertia;
        _still = 0;
    }

    public void Step(float seconds)
    {
        // One that lies still is done until a push wakes it.
        if (IsAsleep || !(seconds > 0)) return;
        Linear += new Vector3(0, -_gravity * seconds, 0);
        Angular *= MathF.Max(0, 1 - seconds);
        var (position, rotation) = Pose;

        _planes.Clear();
        Find(position, -Vector3.UnitY, _reach + MathF.Max(0, -Linear.Y) * seconds + Slack);
        var speed = Linear.Length();
        if (speed > 0.05f && Linear.Y > -0.95f * speed) Find(position, Linear / speed, _reach + speed * seconds + Slack);

        for (var round = 0; round < 6; round++)
            foreach (var (point, normal) in _planes)
                foreach (var corner in _corners)
                {
                    var arm = Vector3.Transform(corner, rotation);
                    var gap = Vector3.Dot(position + arm - point, normal);
                    var velocity = Linear + Vector3.Cross(Angular, arm);
                    var closing = Vector3.Dot(velocity, normal);
                    // Slow enough to reach the plane just at the end of the step.
                    var allowed = -MathF.Max(0, gap) / seconds;
                    if (gap <= Slack && round == 0 && closing < -1) allowed = -closing * _bounce;
                    if (closing >= allowed) continue;
                    var impulse = (allowed - closing) / Resistance(arm, normal);
                    Apply(normal * impulse, arm);
                    var slide = velocity - normal * closing;
                    var sliding = slide.Length();
                    if (sliding < 1e-4f) continue;
                    var along = slide / sliding;
                    Apply(-along * MathF.Min(_friction * impulse, sliding / Resistance(arm, along)), arm);
                }

        position += Linear * seconds;
        var spin = Angular.Length() * seconds;
        if (spin > 1e-6f) rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(Angular), spin) * rotation);
        foreach (var (point, normal) in _planes)
        {
            var deepest = _corners.Min(corner => Vector3.Dot(position + Vector3.Transform(corner, rotation) - point, normal));
            if (deepest < 0) position -= normal * deepest;
        }
        (_debris.Node.Transform.Position, _debris.Node.Transform.Rotation) = (position, rotation);
        _still = _planes.Count > 0 && Linear.LengthSquared() < 0.02f && Angular.LengthSquared() < 0.1f ? _still + seconds : 0;
        if (IsAsleep) (Linear, Angular) = (default, default);
    }

    private void Apply(Vector3 impulse, Vector3 arm)
    {
        Linear += impulse / Mass;
        Angular += Vector3.Cross(arm, impulse) / _inertia;
    }

    private float Resistance(Vector3 arm, Vector3 direction) => 1 / Mass + Vector3.Cross(arm, direction).LengthSquared() / _inertia;

    private void Find(Vector3 origin, Vector3 direction, float distance)
    {
        if (_physics.Raycast(new(origin, direction), distance, uint.MaxValue, includeTriggers: false, ignore: _debris.Owner.Node) is not { } hit) return;
        if (!_planes.Exists(plane => Vector3.Dot(plane.Normal, hit.Normal) > 0.999f && MathF.Abs(Vector3.Dot(plane.Point - hit.Point, hit.Normal)) < Slack)) _planes.Add((hit.Point, hit.Normal));
    }
}
