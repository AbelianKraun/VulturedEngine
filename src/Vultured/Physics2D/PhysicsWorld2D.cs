using System.Numerics;
using Vultured.Physics;

namespace Vultured.Physics2D;

/// <summary>Two fixtures whose boxes overlap, while they do.</summary>
internal sealed class Contact2D(Fixture2D a, Fixture2D b, bool sensor)
{
    internal enum Passage : byte { Undecided, Solid, Passing }

    public Fixture2D A { get; } = a;
    public Fixture2D B { get; } = b;
    /// <summary>One of the two is a trigger.</summary>
    public bool Sensor { get; } = sensor;
    /// <summary>At least one of the two can be pushed.</summary>
    public bool Solves => !Sensor && (BodyA.InverseMass + BodyB.InverseMass + BodyA.InverseInertia + BodyB.InverseInertia > 0);
    public PhysicsBody2D BodyA => A.Body;
    public PhysicsBody2D BodyB => B.Body;
    public Manifold2D Manifold;
    public bool Touching;
    /// <summary>What a one-way collider decided when the two met.</summary>
    public Passage OneWay;
    /// <summary>Place among the contacts that are worked on, or -1 while both bodies rest.</summary>
    public int ActiveIndex = -1;
    /// <summary>What the scripts were told about the two bodies.</summary>
    public Touch? Touch;

    public PhysicsBody2D Other(PhysicsBody2D body) => body == BodyA ? BodyB : BodyA;
}

/// <summary>
/// The 2D physics of a scene, in the XY plane and in metres: bodies, joints, queries and characters. It is separate from
/// <see cref="PhysicsWorld"/>, and bodies of the two never meet. Scripts reach the scene's one through <c>App.Physics2D</c>;
/// <see cref="Scene.Gravity2D"/> is its gravity.
/// <para>
/// The solver is written in C# and runs in the browser as on desktop. It works in small substeps with soft contacts, as
/// Box2D 3 does.
/// </para>
/// </summary>
public sealed partial class PhysicsWorld2D
{
    private readonly List<PhysicsBody2D> _bodies = [];
    private readonly List<PhysicsBody2D> _awake = [];
    private readonly List<Joint2D> _joints = [];
    private readonly List<CharacterController2D> _characters = [];
    private readonly List<Contact2D> _active = [];
    private readonly HashSet<ulong> _pairs = [];
    private readonly BroadPhase2D<Fixture2D> _tree = new();
    private readonly List<Fixture2D> _moved = [];
    private readonly List<Fixture2D> _found = [];
    private readonly Stack<PhysicsBody2D> _waking = [];
    private readonly CollisionMatrix _matrix;
    private int _nextFixture;
    private bool _stepping;

    public PhysicsWorld2D() : this(null) { }

    internal PhysicsWorld2D(CollisionMatrix? matrix) => _matrix = matrix is null ? new() : new(matrix.ToArray());

    /// <summary>Acceleration in m/s² on every dynamic body. In a scene it follows <see cref="Scene.Gravity2D"/>.</summary>
    public Vector2 Gravity { get; set; } = new(0, -9.81f);

    /// <summary>The surface types that materials name. In a scene they are those of <c>App.Surfaces</c>.</summary>
    public SurfaceTypes Surfaces { get; internal init; } = new();

    public IReadOnlyList<PhysicsBody2D> Bodies => _bodies;
    public IReadOnlyList<Joint2D> Joints => _joints;
    /// <summary>The pairs near enough to touch, for tools that draw them.</summary>
    internal IReadOnlyList<Contact2D> ActiveContacts => _active;
    public IReadOnlyList<CharacterController2D> Characters => _characters;
    /// <summary>How many bodies move or have not come to rest yet.</summary>
    public int AwakeBodies => _awake.Count;
    public long StepCount { get; private set; }

    /// <summary>A joint broke because it held more than its limit. It is already gone from the world.</summary>
    public event Action<Joint2D>? JointBroken;

    /// <summary>Adds a body without colliders; <see cref="PhysicsBody2D.AddCollider"/> gives it a shape.</summary>
    /// <param name="angle">Radians, counterclockwise.</param>
    public PhysicsBody2D CreateBody(BodyMotion motion, Vector2 position, float angle = 0) => Create(new(this, motion, position, angle));

    internal PhysicsBody2D Create(PhysicsBody2D body)
    {
        RequireIdle();
        if (!Math2D.IsFinite(body.Pose.P)) throw new ArgumentException("The position must be finite.");
        _bodies.Add(body);
        body.WakeUp();
        return body;
    }

    /// <summary>Removes the body, its colliders and the joints on it.</summary>
    public void Destroy(PhysicsBody2D body)
    {
        RequireIdle();
        if (body.IsDestroyed) return;
        foreach (var joint in body.Joints.ToArray()) Destroy(joint);
        foreach (var collider in body.ColliderList)
        {
            collider.IsDestroyed = true;
            foreach (var fixture in collider.Fixtures) Remove(fixture);
        }
        Settle(body);
        body.IsDestroyed = true;
        body.Forget();
        _bodies.Remove(body);
        // A query hands out a character's body like any other, and the character goes with it.
        if (body.ReportsStatic)
            for (var index = _characters.Count - 1; index >= 0; index--)
                if (_characters[index].Body == body) _characters.RemoveAt(index);
        EndTouches(body);
    }

    /// <summary>Adds a walking capsule. See <see cref="CharacterController2D"/>.</summary>
    /// <param name="feet">The middle of its lower end.</param>
    public CharacterController2D CreateCharacter(Character2DSettings settings, Vector2 feet)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        RequireIdle();
        var character = new CharacterController2D(this, settings, feet);
        _characters.Add(character);
        return character;
    }

    internal void Destroy(CharacterController2D character)
    {
        if (!_characters.Remove(character)) return;
        Destroy(character.Body);
    }

    /// <summary>Whether two layers meet, as the project's collision matrix or a script says.</summary>
    public bool CanLayersCollide(int first, int second) => _matrix.Allows(first, second);

    public void SetLayerCollision(int first, int second, bool enabled)
    {
        _matrix.Set(first, second, enabled);
        foreach (var body in _bodies)
            if (body.Layer == first || body.Layer == second) Refilter(body);
    }

    private void RequireIdle()
    {
        if (_stepping) throw new InvalidOperationException("The 2D physics is stepping.");
    }

    // ---- Fixtures and contacts

    internal void Add(Fixture2D fixture)
    {
        RequireIdle();
        fixture.Id = ++_nextFixture;
        fixture.Leaf = _tree.Add(Fat(fixture, fixture.Hull.Bounds(fixture.Body.Pose)), fixture);
        Queue(fixture);
    }

    internal void Remove(Fixture2D fixture)
    {
        RequireIdle();
        var contacts = fixture.Body.Contacts;
        for (var index = contacts.Count - 1; index >= 0; index--)
            if (contacts[index].A == fixture || contacts[index].B == fixture)
            {
                WakeOther(contacts[index], fixture.Body);
                Destroy(contacts[index]);
            }
        _tree.Remove(fixture.Leaf);
        fixture.Leaf = -1;
    }

    private void Queue(Fixture2D fixture)
    {
        if (fixture.Moved) return;
        fixture.Moved = true;
        _moved.Add(fixture);
    }

    /// <summary>Contacts are made again under the body's new layers.</summary>
    internal void Refilter(PhysicsBody2D body)
    {
        for (var index = body.Contacts.Count - 1; index >= 0; index--)
        {
            WakeOther(body.Contacts[index], body);
            Destroy(body.Contacts[index]);
        }
        foreach (var collider in body.ColliderList)
            foreach (var fixture in collider.Fixtures) Queue(fixture);
        body.WakeUp();
    }

    /// <summary>Follows a body that was put somewhere else.</summary>
    internal void Refit(PhysicsBody2D body)
    {
        foreach (var collider in body.ColliderList)
            foreach (var fixture in collider.Fixtures) Refit(fixture, body, 0);
    }

    private void Refit(Fixture2D fixture, PhysicsBody2D body, float seconds)
    {
        var box = fixture.Hull.Bounds(body.Pose);
        if (seconds > 0) box = box.Swept(body.LinearVelocity * seconds);
        if (_tree.Box(fixture.Leaf).Contains(box)) return;
        _tree.Move(fixture.Leaf, Fat(fixture, box));
        Queue(fixture);
    }

    private static Aabb2 Fat(Fixture2D fixture, in Aabb2 box) => box.Grown(fixture.Body.Motion == BodyMotion.Static ? 0 : 0.1f);

    private static ulong Pair(Fixture2D a, Fixture2D b) => a.Id < b.Id ? (ulong)a.Id << 32 | (uint)b.Id : (ulong)b.Id << 32 | (uint)a.Id;

    /// <summary>Whether two bodies meet at all, whatever their shapes.</summary>
    private bool Meets(Fixture2D a, Fixture2D b)
    {
        var (first, second) = (a.Body, b.Body);
        if (first == second || (a.Collider.Use & b.Collider.Use & ColliderUse.Contacts) == 0) return false;
        if (a.Collider.IsTrigger && b.Collider.IsTrigger) return false;
        var trigger = a.Collider.IsTrigger || b.Collider.IsTrigger;
        if (trigger ? first.Motion == BodyMotion.Static && second.Motion == BodyMotion.Static
            : first.Motion != BodyMotion.Dynamic && second.Motion != BodyMotion.Dynamic && !first.ReportsStatic && !second.ReportsStatic) return false;
        if (!Meets(first.Layer, first.CollidesWith, second)) return false;
        if (trigger) return true;
        foreach (var joint in first.Joints)
            if (!joint.CollideConnected && joint.Other(first) == second) return false;
        return true;
    }

    internal bool Meets(int layer, uint mask, PhysicsBody2D other) =>
        (mask & 1u << other.Layer) != 0 && (other.CollidesWith & 1u << layer) != 0 && _matrix.Allows(layer, other.Layer);

    private void FindPairs()
    {
        foreach (var fixture in _moved)
        {
            fixture.Moved = false;
            if (fixture.Leaf < 0) continue;
            _found.Clear();
            _tree.Query(_tree.Box(fixture.Leaf), _found);
            foreach (var other in _found)
            {
                if (!Meets(fixture, other) || !_pairs.Add(Pair(fixture, other))) continue;
                // Edges come first, and otherwise the order of creation, which keeps runs the same.
                var swap = other.Link is not null || fixture.Link is null && other.Id < fixture.Id;
                var contact = swap ? new Contact2D(other, fixture, fixture.Collider.IsTrigger || other.Collider.IsTrigger)
                    : new Contact2D(fixture, other, fixture.Collider.IsTrigger || other.Collider.IsTrigger);
                contact.BodyA.Contacts.Add(contact);
                contact.BodyB.Contacts.Add(contact);
                // Something put over a resting body wakes it, or neither would notice.
                if (!contact.BodyA.IsAwake && !contact.BodyB.IsAwake)
                {
                    if (contact.BodyA.SleepsOn || contact.BodyB.SleepsOn) continue;
                    contact.BodyA.WakeUp();
                    contact.BodyB.WakeUp();
                }
                Activate(contact);
            }
        }
        _moved.Clear();
    }

    private void Activate(Contact2D contact)
    {
        if (contact.ActiveIndex >= 0) return;
        contact.ActiveIndex = _active.Count;
        _active.Add(contact);
    }

    private void Deactivate(Contact2D contact)
    {
        if (contact.ActiveIndex < 0) return;
        var last = _active[^1];
        _active[contact.ActiveIndex] = last;
        last.ActiveIndex = contact.ActiveIndex;
        _active.RemoveAt(_active.Count - 1);
        contact.ActiveIndex = -1;
    }

    private void Destroy(Contact2D contact)
    {
        Deactivate(contact);
        contact.BodyA.Contacts.Remove(contact);
        contact.BodyB.Contacts.Remove(contact);
        _pairs.Remove(Pair(contact.A, contact.B));
        Release(contact);
    }

    private void UpdateContacts(float seconds)
    {
        // Waking a body appends its contacts, and the loop reaches them.
        for (var index = 0; index < _active.Count; index++)
        {
            var contact = _active[index];
            if (!_tree.Box(contact.A.Leaf).Overlaps(_tree.Box(contact.B.Leaf)))
            {
                Destroy(contact);
                index--;
                continue;
            }
            Update(contact, seconds);
            if (!contact.Touching || contact.Sensor) continue;
            WakeTouched(contact.BodyA, contact.BodyB);
            WakeTouched(contact.BodyB, contact.BodyA);
        }

        void WakeTouched(PhysicsBody2D body, PhysicsBody2D other)
        {
            if (other.IsAwake && !body.IsAwake && body.Motion == BodyMotion.Dynamic) Wake(body);
        }
    }

    private static void Update(Contact2D contact, float seconds)
    {
        var (a, b) = (contact.BodyA, contact.BodyB);
        var pose = b.Pose.In(a.Pose);
        if (contact.Sensor)
        {
            contact.Touching = Distance2D.Closest(contact.A.Hull, contact.B.Hull, pose, out _, out _, out _)
                <= contact.A.Hull.Radius + contact.B.Hull.Radius + 1e-6f;
            return;
        }
        // Contacts are made before the surfaces meet, as far ahead as the two can come in this step.
        var speed = (b.LinearVelocity - a.LinearVelocity).Length() + MathF.Abs(a.AngularVelocity) * a.Extent + MathF.Abs(b.AngularVelocity) * b.Extent;
        var reach = 8 * Math2D.Slop + speed * seconds;
        // A little more to part than to meet. A character keeps a gap, and follows ground that gives way one step late.
        var character = a.ReportsStatic || b.ReportsStatic;
        var touches = character ? contact.Touching ? reach : 4 * Math2D.Slop : (contact.Touching ? 5 : 1) * Math2D.Slop;
        var manifold = contact.A.Link is { } link ? Collide2D.Chain(contact.A.Hull, link, contact.B.Hull, pose, reach)
            : Collide2D.Hulls(contact.A.Hull, contact.B.Hull, pose, reach);
        if (contact.A.Collider.OneWay) PassOneWay(contact, contact.A, contact.B, flipped: false, reach, ref manifold);
        else if (contact.B.Collider.OneWay) PassOneWay(contact, contact.B, contact.A, flipped: true, reach, ref manifold);
        if (manifold.Count > 0)
        {
            manifold.TransformBy(a.Pose);
            manifold.KeepImpulses(contact.Manifold);
        }
        contact.Manifold = manifold;
        contact.Touching = manifold.Count > 0 && manifold.Separation <= touches;
    }

    /// <summary>
    /// A one-way collider decides once per meeting: solid to what is above it and does not rise, open to the rest until the
    /// two are apart again.
    /// </summary>
    private static void PassOneWay(Contact2D contact, Fixture2D platform, Fixture2D other, bool flipped, float reach, ref Manifold2D manifold)
    {
        if (contact.OneWay == Contact2D.Passage.Passing)
        {
            if (manifold.Count > 0 && manifold.Separation <= 0)
            {
                manifold = default;
                return;
            }
            contact.OneWay = Contact2D.Passage.Undecided;
        }
        if (manifold.Count == 0)
        {
            contact.OneWay = Contact2D.Passage.Undecided;
            return;
        }
        var above = platform.AboveOneWay(other.Hull, other.Body.Pose, platform.Body.Pose, out var face, out var normal);
        if (contact.OneWay == Contact2D.Passage.Undecided)
        {
            var rising = Math2D.Dot(other.Body.LinearVelocity - platform.Body.VelocityAt(other.Body.Center), normal);
            if (above >= -4 * Math2D.Slop && rising <= 0.01f) contact.OneWay = Contact2D.Passage.Solid;
            else
            {
                if (manifold.Separation <= 0) contact.OneWay = Contact2D.Passage.Passing;
                manifold = default;
                return;
            }
        }
        // Only the upper side pushes, however the two overlap. A round platform has no side to choose.
        if (platform.Hull.Points.Length < 2) return;
        manifold = Collide2D.Face(platform.Hull, face, other.Hull, other.Body.Pose.In(platform.Body.Pose), reach);
        if (manifold.Count == 0) contact.OneWay = Contact2D.Passage.Undecided;
        if (!flipped) return;
        manifold.TransformBy(platform.Body.Pose.In(other.Body.Pose));
        manifold.Normal = -manifold.Normal;
    }

    // ---- Rest

    /// <summary>Wakes a body and everything it leans on or is joined to.</summary>
    internal void Wake(PhysicsBody2D body)
    {
        if (body.IsAwake)
        {
            body.SleepTime = 0;
            return;
        }
        _waking.Push(body);
        while (_waking.TryPop(out var next))
        {
            if (next.IsAwake || next.IsDestroyed) continue;
            (next.SleepTime, next.SleepsOn) = (0, false);
            next.AwakeIndex = _awake.Count;
            _awake.Add(next);
            foreach (var contact in next.Contacts)
            {
                Activate(contact);
                if (contact is { Touching: true, Sensor: false }) Follow(contact.Other(next));
            }
            foreach (var joint in next.Joints)
                if (joint.Other(next) is { } joined) Follow(joined);
        }

        void Follow(PhysicsBody2D other)
        {
            if (other.Motion == BodyMotion.Dynamic && !other.IsAwake) _waking.Push(other);
        }
    }

    /// <summary>Wakes what rested against a body that moves away or goes.</summary>
    internal void WakeOther(Contact2D contact, PhysicsBody2D body)
    {
        var other = contact.Other(body);
        if (contact is { Touching: true, Sensor: false } && other.Motion == BodyMotion.Dynamic) Wake(other);
    }

    /// <summary>Takes a body out of the simulation where it is.</summary>
    internal void Settle(PhysicsBody2D body)
    {
        if (!body.IsAwake) return;
        var last = _awake[^1];
        _awake[body.AwakeIndex] = last;
        last.AwakeIndex = body.AwakeIndex;
        _awake.RemoveAt(_awake.Count - 1);
        body.AwakeIndex = -1;
        body.Before = body.Pose;
        foreach (var contact in body.Contacts)
            if (!contact.Other(body).IsAwake) Deactivate(contact);
    }

    /// <summary>
    /// Runs one step. The scene steps its world with the 3D physics and the scripts' FixedUpdate; call it only for a world of
    /// your own.
    /// </summary>
    public void Step(float seconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        RequireIdle();
        _stepping = true;
        try
        {
            foreach (var body in _awake)
            {
                body.Before = body.Pose;
                if (body.Motion == BodyMotion.Kinematic) body.Head(seconds);
            }
            FindPairs();
            UpdateContacts(seconds);
            if (SurfaceContacts is { } found) CollectSurfaces(found, seconds);
            Solve(seconds);
        }
        finally { _stepping = false; }
        StepCount++;
        for (var index = _joints.Count - 1; index >= 0; index--)
        {
            if (index >= _joints.Count || !_joints[index].IsOverloaded) continue;
            var broken = _joints[index];
            Destroy(broken);
            JointBroken?.Invoke(broken);
        }
        foreach (var character in _characters.ToArray()) character.Step(seconds);
    }
}
