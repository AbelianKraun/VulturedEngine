using System.Numerics;
using System.Runtime.CompilerServices;
using Vultured.Physics;

namespace Vultured;

public sealed partial class SceneRuntime
{
    private const float TrackStep = 0.06f, LugSpacing = 0.16f;
    private static readonly ConditionalWeakTable<MeshData, StrongBox<(Vector3 Center, Vector3 Half)>> HullBoxes = [];
    private readonly Dictionary<Vehicle, (Vector3 Point, float Travelled, bool Down)[]> _wheelTracks = [];
    private readonly Dictionary<PhysicsBody, (Vector3 Position, Quaternion Rotation)> _pressedBodies = [];
    private readonly HashSet<PhysicsBody> _vehicleBodies = [];
    private readonly List<RaycastHit> _coverHits = [];
    private int _nextPressed;

    /// <summary>What the frame's movement presses into soft ground: feet, wheels and bodies.</summary>
    private void UpdateGroundMarks(float seconds)
    {
        if (_physics is null || !_scene.GroundMarks.Active || !(seconds > 0)) return;
        var settings = _scene.GroundMarks.ActiveSettings;
        if (settings.Characters)
        {
            foreach (var character in _physics.Characters)
                if (!character.IsDestroyed) _services.WalkGroundMarks(character, character.Tag as Node, character.FootPosition, character.IsGrounded);
            _services.EndGroundWalks();
        }
        if (settings.Vehicles) PressWheels();
        if (settings.Bodies) PressBodies(settings.MaxBodies);
    }

    private void PressWheels()
    {
        foreach (var vehicle in _wheelTracks.Keys)
            if (!_physics!.Vehicles.Contains(vehicle)) _wheelTracks.Remove(vehicle);
        foreach (var vehicle in _physics!.Vehicles)
        {
            var states = vehicle.WheelStates;
            if (!_wheelTracks.TryGetValue(vehicle, out var tracks) || tracks.Length != states.Count) _wheelTracks[vehicle] = tracks = new (Vector3, float, bool)[states.Count];
            for (var index = 0; index < tracks.Length; index++)
            {
                var state = states[index];
                ref var track = ref tracks[index];
                if (!state.IsGrounded || state.ContactBody is not { IsDestroyed: false } body)
                {
                    track.Down = false;
                    continue;
                }
                var point = state.ContactPoint;
                var length = Vector3.Distance(point, track.Point);
                var width = vehicle.Description.Wheels[index].Width;
                var ground = new SurfaceHit(_services.Surfaces.Types.Get(body.Surface), body.Tag as Node, point, state.ContactNormal, body.IsDynamic);
                var texel = _scene.GroundMarks.ActiveSettings.TexelSize;
                if (!track.Down || length > 4)
                    _scene.GroundMarks.Press(new StampShape(new(point.X, point.Z), new(width), 0, GroundStampShape.Ellipse, 1), ground);
                else if (length < TrackStep) continue;
                else
                {
                    _scene.GroundMarks.Press(new TrackShape(new(track.Point.X, track.Point.Z), new(point.X, point.Z), width, LugSpacing, track.Travelled, 1, texel), ground);
                    track.Travelled = (track.Travelled + length) % (LugSpacing * 1024);
                }
                (track.Point, track.Down) = (point, true);
            }
        }
    }

    private void PressBodies(int most)
    {
        foreach (var body in _pressedBodies.Keys)
            if (body.IsDestroyed) _pressedBodies.Remove(body);
        _vehicleBodies.Clear();
        foreach (var vehicle in _physics!.Vehicles) _vehicleBodies.Add(vehicle.Body);
        var bodies = _physics.Bodies;
        // Those in the air cost a ray too, so they count.
        var looked = 0;
        for (var count = 0; count < bodies.Count && looked < most; count++)
        {
            _nextPressed = (_nextPressed + 1) % bodies.Count;
            var body = bodies[_nextPressed];
            if (!body.IsDynamic || body.IsDestroyed || body.IsKinematic) continue;
            if (_pressedBodies.TryGetValue(body, out var last) && Vector3.DistanceSquared(last.Position, body.Position) < 0.01f * 0.01f
                && MathF.Abs(Quaternion.Dot(last.Rotation, body.Rotation)) > 0.99995f) continue;
            // The wheels carry a car.
            if (_vehicleBodies.Contains(body)) continue;
            _pressedBodies[body] = (body.Position, body.Rotation);
            foreach (var collider in body.Colliders)
                if (!collider.IsTrigger && collider.Enabled) PressCollider(body, collider);
            looked++;
        }
    }

    private void PressCollider(PhysicsBody body, PhysicsCollider collider)
    {
        var rotation = Quaternion.Normalize(body.Rotation * collider.OffsetRotation);
        var center = body.Position + Vector3.Transform(collider.Offset, body.Rotation);
        Vector3 half;
        IReadOnlyList<MeshData>? hulls = null;
        switch (collider.Shape)
        {
            case ColliderShape.Box box: half = box.Size / 2; break;
            case ColliderShape.Sphere sphere: half = new(sphere.Radius); break;
            case ColliderShape.Capsule capsule: half = new(capsule.Radius, capsule.Height / 2, capsule.Radius); break;
            case ColliderShape.Convex convex:
                var hull = BoxOfHull(convex.Mesh);
                (center, half) = (center + Vector3.Transform(hull.Center, rotation), hull.Half);
                break;
            // Debris of a breakable object, and models with a hull for each part.
            case ColliderShape.ConvexPieces pieces:
                hulls = pieces.Hulls;
                Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
                foreach (var mesh in hulls)
                {
                    var part = BoxOfHull(mesh);
                    (min, max) = (Vector3.Min(min, part.Center - part.Half), Vector3.Max(max, part.Center + part.Half));
                }
                (center, half) = (center + Vector3.Transform((min + max) / 2, rotation), (max - min) / 2);
                break;
            default: return;
        }
        var reach = half.Length();
        if (ProbeGroundUnder(center, reach + 0.5f, body) is not { } hit) return;
        var top = hit.Point.Y + _scene.GroundMarks.DeepestSoftness;
        if (top < center.Y - reach) return;
        switch (collider.Shape)
        {
            case ColliderShape.Sphere sphere: _scene.GroundMarks.Press(new PressedBody(center, center, sphere.Radius, hit.Point.Y), hit); break;
            case ColliderShape.Capsule capsule:
                var end = Vector3.Transform(new(0, capsule.Height / 2 - capsule.Radius, 0), rotation);
                _scene.GroundMarks.Press(new PressedBody(center - end, center + end, capsule.Radius, hit.Point.Y), hit);
                break;
            case ColliderShape.ConvexPieces:
                var origin = body.Position + Vector3.Transform(collider.Offset, body.Rotation);
                foreach (var mesh in hulls!)
                {
                    var part = BoxOfHull(mesh);
                    var middle = origin + Vector3.Transform(part.Center, rotation);
                    if (middle.Y - part.Half.Length() <= top) _scene.GroundMarks.Press(new PressedBody(middle, rotation, part.Half, hit.Point.Y), hit);
                }
                break;
            default: _scene.GroundMarks.Press(new PressedBody(center, rotation, half, hit.Point.Y), hit); break;
        }
    }

    private static (Vector3 Center, Vector3 Half) BoxOfHull(MeshData hull) => HullBoxes.GetValue(hull, static mesh => new(BoxOf(mesh))).Value;

    private static (Vector3 Center, Vector3 Half) BoxOf(MeshData mesh)
    {
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (var vertex in mesh.Vertices) (min, max) = (Vector3.Min(min, vertex.Position), Vector3.Max(max, vertex.Position));
        return ((min + max) / 2, (max - min) / 2);
    }

    /// <summary>The ground that stays under a body, past the body itself and others that move.</summary>
    private SurfaceHit? ProbeGroundUnder(Vector3 origin, float distance, PhysicsBody self)
    {
        _physics!.RaycastAll(new Ray(origin, -Vector3.UnitY), distance, _coverHits);
        foreach (var hit in _coverHits)
            if (hit.Distance > 0 && hit.Body.IsStatic && !ReferenceEquals(hit.Body, self)) return hit;
        return TerrainBelow(origin, distance);
    }

    /// <summary>Whether something that stays above a point keeps the snow off it.</summary>
    private bool CoveredFromSky(Vector3 point)
    {
        if (_physics is null) return false;
        _physics.RaycastAll(new Ray(point + Vector3.UnitY * 0.3f, Vector3.UnitY), 60, _coverHits);
        foreach (var hit in _coverHits)
            if (hit.Distance > 0 && hit.Body.IsStatic) return true;
        return false;
    }
}
