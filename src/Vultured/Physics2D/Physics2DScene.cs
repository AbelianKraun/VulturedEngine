using System.Numerics;
using Silk.NET.Input;
using Vultured.Physics;

namespace Vultured.Physics2D;

/// <summary>
/// Keeps the 2D world of a running scene and its nodes together. Before each step it looks at the components, so what a
/// script adds, changes or removes takes effect in the next one. The desktop and the web player use the same.
/// </summary>
internal sealed class Physics2DScene(Scene scene, CollisionMatrix? matrix, SurfaceEffects surfaces)
{
    private sealed class BodyEntry(Node node)
    {
        public readonly Node Node = node;
        public RigidBody2DSettings? Settings;
        public PhysicsBody2D? Body;
        public Vector2 Scale;
        public Follower Follower = new(node);
        /// <summary>Where a static or kinematic node was last read.</summary>
        public Placement2D Seen;
        public long Stamp;
        public bool Warned;
    }

    private sealed class CharacterEntry(Node node)
    {
        public readonly Node Node = node;
        public Character2DSettings? Settings;
        public CharacterController2D? Controller;
        public Follower Follower = new(node);
        public long Stamp;
        public bool JumpHeld, DropHeld;
    }

    private sealed class JointEntry(Node node)
    {
        public readonly Node Node = node;
        public Joint2DSettings? Settings;
        public Joint2D? Joint;
        public PhysicsBody2D? A, B;
        public int Bodies = -1;
        public long Stamp;
    }

    /// <summary>Writes poses into a node and notices when something else moved it.</summary>
    private sealed class Follower(Node node)
    {
        private Vector3 _position;
        private Quaternion _rotation;
        private Pose2? _written;

        /// <summary>The node is where it was left.</summary>
        public void Take() => (_position, _rotation, _written) = (node.Transform.Position, node.Transform.Rotation, null);

        public bool PositionChanged => node.Transform.Position != _position;
        public bool RotationChanged => node.Transform.Rotation != _rotation;
        public bool Changed => PositionChanged || RotationChanged;

        /// <summary>Puts the node at a pose in the plane. Its depth and its tilt out of the plane stay.</summary>
        public void Write(in Pose2 pose, bool turns, Vector2? scale = null)
        {
            if (_written == pose && node.Parent?.WorldMatrix.IsIdentity != false) return;
            if (Local(pose, turns, scale) is not { } local) return;
            node.Transform.Position = local.Position;
            if (local.Rotation != node.Transform.Rotation) node.Transform.Rotation = local.Rotation;
            Take();
            _written = pose;
        }

        /// <summary>The local transform that puts the node at a pose in the plane, or null when it has no extent there.</summary>
        public (Vector3 Position, Quaternion Rotation)? Local(in Pose2 pose, bool turns, Vector2? scale)
        {
            if (!Placement2D.TryRead(node, out var now, scale)) return null;
            var parent = node.Parent?.WorldMatrix ?? Matrix4x4.Identity;
            var position = new Vector3(pose.P, node.WorldMatrix.M43);
            var rotation = node.Transform.Rotation;
            var turn = turns ? pose.Q.Then(now.Pose.Q.Inverse).Angle : 0;
            if (parent.IsIdentity) return (position, turn == 0 ? rotation : Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, turn) * rotation));
            if (!Matrix4x4.Invert(parent, out var inverse)) return null;
            if (turn != 0 && Matrix4x4.Decompose(parent, out _, out var above, out _))
                rotation = Quaternion.Normalize(Quaternion.Inverse(above) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, turn) * above * rotation);
            return (Vector3.Transform(position, inverse), rotation);
        }
    }

    private readonly Dictionary<Node, BodyEntry> _bodies = [];
    private readonly Dictionary<Node, CharacterEntry> _characters = [];
    private readonly Dictionary<Node, JointEntry> _joints = [];
    private readonly Dictionary<Node, TilemapBody2D> _tilemaps = [];
    private readonly List<Node> _maps = [];
    private readonly HashSet<Node> _seenMaps = [];
    private PhysicsWorld2D? _world;
    private long _stamp;
    /// <summary>Changes when a body is made or goes, for the joints between them.</summary>
    private int _bodiesVersion;

    /// <summary>The scene's 2D world, made on first use.</summary>
    public PhysicsWorld2D World
    {
        get
        {
            if (_world is not null) return _world;
            Start();
            Sync();
            return _world!;
        }
    }

    /// <summary>The world if something used it already, for tools that only look.</summary>
    internal PhysicsWorld2D? Started => _world;

    /// <summary>What it holds per node, for tests of leaks.</summary>
    internal int Tracked => _bodies.Count + _characters.Count + _joints.Count + _tilemaps.Count;

    public PhysicsBody2D? GetBody(Node node)
    {
        if (node.Components?.RigidBody2D is not { } settings) return null;
        if (!_bodies.TryGetValue(node, out var entry) || !ReferenceEquals(entry.Settings, settings)) Sync();
        return _bodies.TryGetValue(node, out entry) && entry.Body is { IsDestroyed: false } body ? body : null;
    }

    public CharacterController2D? GetCharacter(Node node)
    {
        if (node.Components?.Character2D is not { } settings) return null;
        if (!_characters.TryGetValue(node, out var entry) || !ReferenceEquals(entry.Settings, settings)) Sync();
        return _characters.TryGetValue(node, out entry) && entry.Controller is { Body.IsDestroyed: false } controller ? controller : null;
    }

    public Joint2D? GetJoint(Node node)
    {
        if (node.Components?.Joint2D is not { } settings) return null;
        if (!_joints.TryGetValue(node, out var entry) || !ReferenceEquals(entry.Settings, settings)) Sync();
        return _joints.TryGetValue(node, out entry) && entry.Joint is { IsDestroyed: false } joint ? joint : null;
    }

    /// <summary>One fixed step: the nodes' changes, the simulation, then the callbacks of the scripts.</summary>
    public void Step(float seconds, ScriptSession? scripts)
    {
        Sync();
        if (_world is not { } world) return;
        if (world.Gravity != scene.Gravity2D)
        {
            world.Gravity = scene.Gravity2D;
            foreach (var body in world.Bodies) body.WakeUp();
        }
        world.Step(seconds);
        if (scripts is not null) world.Report(scripts);
    }

    /// <summary>Puts the nodes between the last two steps, once per frame.</summary>
    public void Present(float alpha)
    {
        if (_world is null) return;
        foreach (var entry in _bodies.Values)
        {
            if (entry.Body is not { IsDestroyed: false } body || body.Motion == BodyMotion.Static) continue;
            if (body.Motion == BodyMotion.Kinematic)
            {
                // Its node leads while it is moved, and follows a velocity a script gave the body.
                if (body.FollowsNode || body.Pose == entry.Seen.Pose && body.Before == body.Pose) continue;
                if (!Placement2D.TryRead(entry.Node, out var now) || !Same(now, entry.Seen)) continue;
                entry.Follower.Write(body.Interpolated(alpha), turns: true);
                if (Placement2D.TryRead(entry.Node, out now)) entry.Seen = now;
                continue;
            }
            if (!entry.Follower.Changed) entry.Follower.Write(body.Interpolated(alpha), turns: true, entry.Scale);
        }
        foreach (var entry in _characters.Values)
            if (entry.Controller is { Body.IsDestroyed: false } controller && !entry.Follower.Changed)
                entry.Follower.Write(new(controller.GetInterpolatedPosition(alpha), Rot2.Identity), turns: false);
    }

    /// <summary>The local transform the node of a dynamic body will show for where the last step left it.</summary>
    internal (Vector3 Position, Quaternion Rotation)? NodePose(Node node) =>
        _bodies.TryGetValue(node, out var entry) && entry.Body is { } body ? entry.Follower.Local(body.Pose, turns: true, entry.Scale) : null;

    /// <summary>Puts the body or character of a node that was moved already at a pose, as a rewind does. It keeps its velocity.</summary>
    internal void Place(Node node, Pose2 pose)
    {
        if (_bodies.TryGetValue(node, out var entry) && entry.Body is { IsDestroyed: false } body)
        {
            if (body.Pose != pose) body.SetPose(pose);
            entry.Follower.Take();
            if (Placement2D.TryRead(node, out var place, entry.Scale)) entry.Seen = place;
        }
        if (_characters.TryGetValue(node, out var character) && character.Controller is { Body.IsDestroyed: false } controller)
        {
            controller.Position = pose.P;
            character.Follower.Take();
        }
    }

    /// <summary>Walks and jumps the characters that listen to the keyboard. Null while something else has it.</summary>
    public void ReadKeys(IKeyboard? keys)
    {
        foreach (var entry in _characters.Values)
        {
            if (entry.Controller is not { Body.IsDestroyed: false } controller || entry.Settings is not { Keyboard: true } settings) continue;
            var way = 0;
            if (Down(Key.D) || Down(Key.Right)) way++;
            if (Down(Key.A) || Down(Key.Left)) way--;
            controller.Move(way * settings.MoveSpeed);
            var (jump, drop) = (Down(Key.Space), Down(Key.S) || Down(Key.Down));
            if (jump && !entry.JumpHeld) controller.Jump();
            if (drop && !entry.DropHeld) controller.DropThrough();
            (entry.JumpHeld, entry.DropHeld) = (jump, drop);
        }

        bool Down(Key key) => keys?.IsKeyPressed(key) == true;
    }

    /// <summary>Lets go of nodes that leave the scene, without waiting for the next step.</summary>
    public void Remove(IEnumerable<Node> nodes)
    {
        foreach (var node in nodes)
        {
            if (_joints.Remove(node, out var joint)) joint.Joint?.Destroy();
            if (_bodies.Remove(node, out var body)) Drop(body);
            if (_characters.Remove(node, out var character)) character.Controller?.Destroy();
            if (_tilemaps.Remove(node, out var map)) map.Destroy();
        }
    }

    private void Drop(BodyEntry entry)
    {
        entry.Body?.Destroy();
        entry.Body = null;
        _bodiesVersion++;
    }

    private void Sync()
    {
        _stamp++;
        _maps.Clear();
        Visit(scene.Root);
        if (_world is null) return;

        foreach (var (node, entry) in _bodies)
            if (entry.Stamp != _stamp)
            {
                Drop(entry);
                _bodies.Remove(node);
            }
        foreach (var (node, entry) in _characters)
            if (entry.Stamp != _stamp)
            {
                entry.Controller?.Destroy();
                _characters.Remove(node);
            }
        foreach (var (node, entry) in _joints)
        {
            if (entry.Stamp != _stamp)
            {
                entry.Joint?.Destroy();
                _joints.Remove(node);
            }
            else SyncJoint(entry);
        }

        _seenMaps.Clear();
        foreach (var node in _maps)
        {
            _seenMaps.Add(node);
            if (!_tilemaps.TryGetValue(node, out var map)) _tilemaps.Add(node, map = new(node));
            map.Sync(scene, _world);
        }
        foreach (var (node, map) in _tilemaps)
            if (!_seenMaps.Contains(node))
            {
                map.Destroy();
                _tilemaps.Remove(node);
            }
    }

    private void Visit(Node node)
    {
        if (node.Components is { } components)
        {
            if (components.Tilemap is not null) _maps.Add(node);
            if (components.RigidBody2D is { } body) SyncBody(node, body);
            if (components.Character2D is { } character) SyncCharacter(node, character);
            if (components.Joint2D is not null)
            {
                if (!_joints.TryGetValue(node, out var joint)) _joints.Add(node, joint = new(node));
                joint.Stamp = _stamp;
            }
        }
        var children = node.Children;
        for (var index = 0; index < children.Count; index++)
            if (!children[index].Transient) Visit(children[index]);
    }

    private PhysicsWorld2D Start() => _world ??= new(matrix)
    {
        Gravity = scene.Gravity2D, Surfaces = surfaces.Types, SurfaceContacts = surfaces.Contacts,
    };

    private void SyncBody(Node node, RigidBody2DSettings settings)
    {
        if (!_bodies.TryGetValue(node, out var entry)) _bodies.Add(node, entry = new(node));
        entry.Stamp = _stamp;
        var changed = !ReferenceEquals(entry.Settings, settings);
        if (changed && settings.Problem is { } problem)
        {
            entry.Settings = settings;
            Drop(entry);
            Log.Write(LogLevel.Warning, $"Rigid body 2D on '{node.Name}': {problem}", new(LogTopic.Game, node));
            return;
        }
        if (!changed && entry.Body is null or { IsDestroyed: true } && !entry.Warned) return;
        var turning = entry.Body is { Motion: BodyMotion.Dynamic } && !entry.Follower.RotationChanged;
        if (!Placement2D.TryRead(node, out var place, turning ? entry.Scale : null))
        {
            // A node may turn edge-on or shrink to nothing for a while. Its body stays where it was.
            if (changed && !entry.Warned)
                Log.Write(LogLevel.Warning, $"Rigid body 2D on '{node.Name}': the node has no extent in the XY plane.", new(LogTopic.Game, node));
            if (entry.Body is null) (entry.Settings, entry.Warned) = (settings, true);
            return;
        }
        entry.Warned = false;
        if (entry.Body is not { IsDestroyed: false } body)
        {
            entry.Body = body = Start().CreateBody(settings.Motion, place.Pose.P);
            body.SetPose(place.Pose);
            body.Tag = node;
            _bodiesVersion++;
            Apply(body, settings, null, place.Scale);
            if (settings.StartAsleep && settings.Motion == BodyMotion.Dynamic) body.Sleep();
            (entry.Settings, entry.Scale, entry.Seen) = (settings, place.Scale, place);
            entry.Follower.Take();
            return;
        }
        if (changed || !Placement2D.Near(place.Scale, entry.Scale))
        {
            Apply(body, settings, Placement2D.Near(place.Scale, entry.Scale) ? entry.Settings : null, place.Scale);
            (entry.Settings, entry.Scale) = (settings, place.Scale);
        }
        switch (body.Motion)
        {
            case BodyMotion.Dynamic when entry.Follower.Changed:
                // What a script leaves alone stays as the simulation has it, not as it was drawn.
                body.SetPose(new Pose2(entry.Follower.PositionChanged ? place.Pose.P : body.Pose.P, entry.Follower.RotationChanged ? place.Pose.Q : body.Pose.Q));
                entry.Follower.Take();
                break;
            case BodyMotion.Kinematic when !Same(place, entry.Seen):
                body.FollowNode(place.Pose);
                break;
            case BodyMotion.Static when !Same(place, entry.Seen):
                body.SetPose(place.Pose);
                break;
        }
        entry.Seen = place;
    }

    private static bool Same(in Placement2D a, in Placement2D b) => a.Pose == b.Pose;

    private static void Apply(PhysicsBody2D body, RigidBody2DSettings settings, RigidBody2DSettings? last, Vector2 scale)
    {
        body.Motion = settings.Motion;
        (body.Layer, body.CollidesWith) = (settings.Layer, settings.CollidesWith);
        (body.LinearDamping, body.AngularDamping, body.GravityScale) = (settings.LinearDamping, settings.AngularDamping, settings.GravityScale);
        (body.Continuous, body.CanSleep) = (settings.Continuous, settings.CanSleep);
        if (last is null || !last.Colliders.SequenceEqual(settings.Colliders))
        {
            foreach (var collider in body.Colliders.ToArray()) collider.Destroy();
            foreach (var item in settings.Colliders)
            {
                var shape = item.ToShape(scale);
                if (shape.Problem is not null) continue;
                var (offset, angle) = item.Place(scale);
                body.AddCollider(shape, offset, angle, new(item.Friction, item.Bounce) { Surface = item.Surface }, item.IsTrigger, item.OneWay);
            }
        }
        body.FixedRotation = settings.FixedRotation;
        body.Mass = settings.Mass;
    }

    private void SyncCharacter(Node node, Character2DSettings settings)
    {
        if (!_characters.TryGetValue(node, out var entry)) _characters.Add(node, entry = new(node));
        entry.Stamp = _stamp;
        if (!ReferenceEquals(entry.Settings, settings))
        {
            entry.Settings = settings;
            if (settings.Problem is { } problem)
            {
                entry.Controller?.Destroy();
                entry.Controller = null;
                Log.Write(LogLevel.Warning, $"Character 2D on '{node.Name}': {problem}", new(LogTopic.Game, node));
                return;
            }
            if (entry.Controller is { Body.IsDestroyed: false } running) running.Configure(settings);
            else
            {
                entry.Controller = Start().CreateCharacter(settings, Feet(node));
                entry.Controller.Body.Tag = node;
                entry.Follower.Take();
            }
        }
        if (entry.Controller is not { Body.IsDestroyed: false } controller || !entry.Follower.PositionChanged) return;
        controller.Position = Feet(node);
        entry.Follower.Take();

        static Vector2 Feet(Node node) => new(node.WorldMatrix.M41, node.WorldMatrix.M42);
    }

    private void SyncJoint(JointEntry entry)
    {
        if (entry.Node.Components?.Joint2D is not { } settings) return;
        var changed = !ReferenceEquals(entry.Settings, settings);
        if (!changed && entry.Bodies == _bodiesVersion) return;
        var last = entry.Settings;
        (entry.Settings, entry.Bodies) = (settings, _bodiesVersion);
        var problem = settings.Problem;
        PhysicsBody2D? a = null, b = null;
        problem ??= Find(settings.BodyA, entry.Node, out a) ?? Find(settings.BodyB, null, out b);
        problem ??= a == b ? "it needs one body and the world, or two different bodies."
            : (a?.Motion ?? BodyMotion.Static) != BodyMotion.Dynamic && (b?.Motion ?? BodyMotion.Static) != BodyMotion.Dynamic
                ? "at least one of its bodies must be dynamic." : null;
        if (problem is not null)
        {
            entry.Joint?.Destroy();
            (entry.Joint, entry.A, entry.B) = (null, null, null);
            if (changed) Log.Write(LogLevel.Warning, $"Joint 2D on '{entry.Node.Name}': {problem}", new(LogTopic.Game, entry.Node));
            return;
        }
        var same = entry.A == a && entry.B == b;
        // A joint that broke stays broken until its settings or its bodies change.
        if (!changed && same) return;
        if (same && entry.Joint is { IsDestroyed: false } running && last is not null && last.Kind == settings.Kind
            && (last.Anchor, last.ConnectedAnchor, last.Axis) == (settings.Anchor, settings.ConnectedAnchor, settings.Axis))
        {
            Apply(running, settings);
            return;
        }
        entry.Joint?.Destroy();
        (entry.A, entry.B) = (a, b);
        var anchor = At(entry.Node, settings.Anchor);
        var axis = Vector3.TransformNormal(new(settings.Axis, 0), entry.Node.WorldMatrix);
        entry.Joint = settings.Kind switch
        {
            Joint2DKind.Distance or Joint2DKind.Spring => _world!.CreateDistanceJoint(a, b, anchor,
                b?.Tag is Node other ? At(other, settings.ConnectedAnchor) : settings.ConnectedAnchor),
            Joint2DKind.Hinge => _world!.CreateHingeJoint(a, b, anchor),
            Joint2DKind.Slider => _world!.CreateSliderJoint(a, b, anchor, new(axis.X, axis.Y)),
            Joint2DKind.Wheel => _world!.CreateWheelJoint(a, b, anchor, new(axis.X, axis.Y)),
            _ => _world!.CreateFixedJoint(a, b, anchor),
        };
        entry.Joint.Tag = entry.Node;
        Apply(entry.Joint, settings);
    }

    /// <summary>A point of a node in the world; on a body, where the simulation has it.</summary>
    private Vector2 At(Node node, Vector2 local)
    {
        if (_bodies.TryGetValue(node, out var entry) && entry.Body is { } body) return body.Pose.Apply(local * entry.Scale);
        var world = Vector3.Transform(new Vector3(local, 0), node.WorldMatrix);
        return new(world.X, world.Y);
    }

    /// <summary>The body of the node <paramref name="id"/> names, or of <paramref name="fallback"/>, or null for the world.</summary>
    private string? Find(string? id, Node? fallback, out PhysicsBody2D? body)
    {
        body = null;
        if (string.IsNullOrEmpty(id))
        {
            if (fallback is not null && _bodies.TryGetValue(fallback, out var own)) body = own.Body;
            return null;
        }
        if (Guid.TryParse(id, out var guid))
            foreach (var (node, entry) in _bodies)
                if (node.Id == guid) body = entry.Body;
        return body is null ? $"the node '{id}' has no Rigid body 2D." : null;
    }

    private static void Apply(Joint2D joint, Joint2DSettings settings)
    {
        joint.CollideConnected = settings.CollideConnected;
        joint.BreakForce = settings.BreakForce;
        var motor = settings.Motor ? settings.MaxMotorForce : 0;
        switch (joint)
        {
            case DistanceJoint2D distance:
                var length = settings.Length > 0 ? settings.Length : distance.InitialLength;
                if (settings.Kind == Joint2DKind.Spring) distance.SetSpring(length, settings.Frequency, settings.DampingRatio);
                else distance.SetSpring(length, 0);
                if (settings.Limit) distance.SetRange(MathF.Max(0, settings.Lower), settings.Upper);
                break;
            case HingeJoint2D hinge:
                if (settings.Limit) hinge.SetLimits(float.DegreesToRadians(settings.Lower), float.DegreesToRadians(settings.Upper));
                else hinge.ClearLimits();
                hinge.SetMotor(float.DegreesToRadians(settings.MotorSpeed), motor);
                break;
            case LineJoint2D line:
                if (settings.Limit) line.SetLimits(settings.Lower, settings.Upper);
                else line.ClearLimits();
                if (line is WheelJoint2D wheel)
                {
                    wheel.SetSpring(settings.Frequency, settings.DampingRatio);
                    wheel.SetMotor(float.DegreesToRadians(settings.MotorSpeed), motor);
                }
                else if (line is SliderJoint2D slider) slider.SetMotor(settings.MotorSpeed, motor);
                break;
        }
    }
}
