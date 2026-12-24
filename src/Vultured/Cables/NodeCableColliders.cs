using System.Numerics;
using Vultured.Physics;

namespace Vultured;

/// <summary>
/// The colliders of a scene read from its Body components, for a host without a 3D physics world: the web player. Boxes,
/// spheres and capsules count, where their nodes are; mesh shapes do not. One instance serves all cables of a scene.
/// </summary>
internal sealed class NodeCableColliders(Scene scene)
{
    private struct Entry
    {
        public Node Node;
        public FluidCollider Collider;
    }

    /// <summary>A node with a Body component, which nothing moves but scripts and animation.</summary>
    private sealed class NodeBody(Node node) : ICableBody
    {
        public Node Node => node;
        public bool IsGone => node.Components?.Body is null;
        public bool IsPulled => false;
        public bool IsSleeping => false;
        public Vector3 CenterOfMass => node.WorldMatrix.Translation;
        public Vector3 LinearVelocity => Vector3.Zero;
        public Vector3 AngularVelocity => Vector3.Zero;
        public (Vector3 Linear, Vector3 Angular) Drift(float seconds) => default;
        public (Vector3 Linear, Vector3 Angular) VelocityChange(Vector3 impulse, Vector3 angularImpulse) => default;
        public Vector3 Follow(Node node, Vector3 point) => point;
        public void Pull(Vector3 impulse, Vector3 angularImpulse) { }
        public void WakeUp() { }
    }

    private Entry[] _entries = new Entry[16];
    private int _count;
    private long _collected = -1;
    private Dictionary<(Node, int), Vector3> _centers = [], _before = [];

    public static ICableBody? Body(Node node) => node.Components?.Body is null ? null : new NodeBody(node);

    public ICableContacts Create() => new Contacts(this);

    private void Collect(float seconds)
    {
        if (_collected == scene.Cables.Steps) return;
        _collected = scene.Cables.Steps;
        _count = 0;
        (_before, _centers) = (_centers, _before);
        _centers.Clear();
        Collect(scene.Root, seconds);
    }

    private void Collect(Node node, float seconds)
    {
        if (node.Components?.Body is { } body)
            foreach (var part in CompoundShapes.Of(node))
            {
                if (part.Settings is not { Enabled: true, IsTrigger: false, Shape: BodyShape.Box or BodyShape.Sphere or BodyShape.Capsule }
                    || !Matrix4x4.Decompose(part.Node.WorldMatrix, out var scale, out var rotation, out var origin)
                    || !Scene.TryFluidShape(part.Node, part.Settings, body.Layer, scale, rotation, origin, out var collider)) continue;
                var key = (part.Node, part.Index);
                _centers[key] = collider.Position;
                var velocity = _before.TryGetValue(key, out var before) ? (collider.Position - before) / seconds : Vector3.Zero;
                if (_count == _entries.Length) Array.Resize(ref _entries, 2 * _count);
                _entries[_count++] = new() { Node = node, Collider = collider with { LinearVelocity = velocity } };
            }
        var children = node.Children;
        for (var index = 0; index < children.Count; index++) Collect(children[index], seconds);
    }

    private sealed class Contacts(NodeCableColliders owner) : ICableContacts
    {
        private readonly List<int> _near = [];

        public void Gather(CableChain chain, float seconds)
        {
            owner.Collect(seconds);
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            var fastest = 0f;
            for (var joint = 0; joint < chain.Joints; joint++)
            {
                (min, max) = (Vector3.Min(min, chain.X[joint]), Vector3.Max(max, chain.X[joint]));
                fastest = MathF.Max(fastest, chain.V[joint].Length());
            }
            var reach = new Vector3(chain.Radius + 2 * fastest * seconds + 0.05f);
            (min, max) = (min - reach, max + reach);
            _near.Clear();
            for (var index = 0; index < owner._count; index++)
            {
                ref var entry = ref owner._entries[index];
                var box = entry.Collider.Bounds;
                if ((entry.Collider.LayerBit & chain.LayerMask) == 0 || min.X > box.Max.X || min.Y > box.Max.Y || min.Z > box.Max.Z
                    || max.X < box.Min.X || max.Y < box.Min.Y || max.Z < box.Min.Z || Holds(chain, entry.Node)) continue;
                _near.Add(index);
            }
        }

        public int Signature
        {
            get
            {
                var hash = _near.Count;
                foreach (var index in _near) hash = HashCode.Combine(hash, owner._entries[index].Collider.Position, owner._entries[index].Collider.Rotation);
                return hash;
            }
        }

        private static bool Holds(CableChain chain, Node node)
        {
            foreach (var holder in chain.Holders)
                if (holder is NodeBody body && body.Node == node) return true;
            return false;
        }

        public void Resolve(CableChain chain, float h)
        {
            Array.Clear(chain.Normals);
            foreach (var index in _near)
            {
                ref var collider = ref owner._entries[index].Collider;
                for (var joint = 0; joint < chain.Joints; joint++)
                {
                    if (chain.W[joint] == 0) continue;
                    var gap = collider.SignedDistance(chain.X[joint], out var normal) - chain.Radius;
                    if (gap >= CableChain.Skin) continue;
                    chain.Normals[joint] = normal;
                    if (gap >= 0) continue;
                    var pushed = chain.X[joint] - normal * gap;
                    var slide = pushed - chain.Previous[joint] - collider.LinearVelocity * h;
                    slide -= normal * Vector3.Dot(slide, normal);
                    var length = slide.Length();
                    if (length > 1e-9f) pushed -= slide * MathF.Min(1, chain.Friction * -gap / length);
                    chain.X[joint] = pushed;
                }
            }
        }

        public void End(CableChain chain) { }
    }
}
