using System.Numerics;

namespace Vultured.Physics;

/// <summary>
/// The body of a node with the Colliders components that join it. Before each step it follows what scripts did to them:
/// components set or cleared, nodes added, removed or moved below the body.
/// </summary>
internal sealed class CompoundBody(Node node, PhysicsBody body, Vector3 scale)
{
    private sealed class Holder(Node node)
    {
        public Node Node { get; } = node;
        public ColliderSettings[] Shapes { get; set; } = [];
        public Matrix4x4 ToBody { get; set; }
        /// <summary>One for each of <see cref="Shapes"/>, null where the shape could not be made.</summary>
        public PhysicsCollider?[] Colliders { get; set; } = [];
    }

    private readonly List<Holder> _holders = [];
    private long _edits = -1;

    public void Sync()
    {
        if (body.IsDestroyed) return;
        if (_edits != Node.Edits)
        {
            _edits = Node.Edits;
            Match();
        }
        // Only shapes on nodes below can move.
        foreach (var holder in _holders)
            if (holder.Node != node && CompoundShapes.ToBody(holder.Node, node) is var toBody && toBody != holder.ToBody)
                Update(holder, holder.Shapes, toBody);
    }

    private void Match()
    {
        if (_holders.Count == 0 && !CompoundShapes.HasMore(node)) return;
        var found = CompoundShapes.Holders(node).ToArray();
        _holders.RemoveAll(holder =>
        {
            if (found.Any(item => item.Node == holder.Node)) return false;
            Update(holder, [], holder.ToBody);
            return true;
        });
        foreach (var (at, settings) in found)
        {
            var holder = _holders.Find(item => item.Node == at);
            if (holder is null) _holders.Add(holder = new(at));
            var toBody = CompoundShapes.ToBody(at, node);
            if (!ReferenceEquals(holder.Shapes, settings.Shapes) || holder.ToBody != toBody) Update(holder, settings.Shapes, toBody);
            foreach (var (collider, index) in holder.Colliders.Select((collider, index) => (collider, index)))
                if (collider is { IsDestroyed: false }) collider.Name = PartName(at, holder.Shapes[index]);
        }
    }

    private static string? PartName(Node at, ColliderSettings shape) => string.IsNullOrEmpty(shape.Name) ? at.Name : shape.Name;

    private void Update(Holder holder, ColliderSettings[] shapes, Matrix4x4 toBody)
    {
        var (before, colliders) = (holder.Shapes, holder.Colliders);
        for (var index = shapes.Length; index < colliders.Length; index++) colliders[index]?.Destroy();
        Array.Resize(ref colliders, shapes.Length);
        var problem = CompoundShapes.TryPose(holder.Node, toBody, scale, out var pose);
        CompoundShapes.TryPose(holder.Node, holder.ToBody, scale, out var last);
        for (var index = 0; index < shapes.Length; index++)
        {
            var known = index < before.Length ? before[index] : null;
            try
            {
                if ((problem ?? shapes[index].Problem) is { } wrong) throw new InvalidOperationException(wrong);
                if (colliders[index] is { IsDestroyed: false } collider && known is not null)
                    PhysicsAuthoring.Apply(collider, holder.Node, known, shapes[index], last, pose);
                else if (colliders[index] is null || shapes[index] != known)
                {
                    colliders[index] = PhysicsAuthoring.AddCollider(body, holder.Node, shapes[index], pose.Scale, pose.Position, pose.Rotation);
                    colliders[index]!.Part = index;
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                colliders[index]?.Destroy();
                colliders[index] = null;
                Log.Write(LogLevel.Warning, $"Collider {index} of '{holder.Node.Name}' has no shape: {exception.Message}", new(LogTopic.Game, holder.Node));
            }
        }
        (holder.Shapes, holder.Colliders, holder.ToBody) = (shapes, colliders, toBody);
    }
}
