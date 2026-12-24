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
        /// <summary>The one <see cref="Colliders"/> were made with.</summary>
        public Vector3 Scale { get; set; } = Vector3.One;
        /// <summary>One for each of <see cref="Shapes"/>, null where the shape could not be made.</summary>
        public PhysicsCollider?[] Colliders { get; set; } = [];
        /// <summary>Why a shape could not be made, for each of <see cref="Shapes"/>.</summary>
        public string?[] Problems { get; set; } = [];
    }

    private readonly List<Holder> _holders = [];
    private long _edits = -1;

    public void Sync()
    {
        if (body.IsDestroyed) return;
        if (_edits != Node.Edits)
        {
            _edits = Node.Edits;
            if (_holders.Count > 0 || CompoundShapes.HasMore(node)) Match();
        }
        // Only shapes on nodes below can move.
        foreach (var holder in _holders)
            if (holder.Node != node && CompoundShapes.ToBody(holder.Node, node) is var toBody && toBody != holder.ToBody)
                Update(holder, holder.Shapes, toBody);
    }

    private void Match()
    {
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
        var (before, colliders, problems) = (holder.Shapes, holder.Colliders, holder.Problems);
        for (var index = shapes.Length; index < colliders.Length; index++) colliders[index]?.Destroy();
        Array.Resize(ref colliders, shapes.Length);
        Array.Resize(ref problems, shapes.Length);
        var problem = CompoundShapes.TryPose(holder.Node, toBody, scale, out var pose);
        CompoundShapes.TryPose(holder.Node, holder.ToBody, scale, out var last);
        // Turning a node changes the scale read back from its matrix by a rounding, and a shape made again forgets what it touches.
        last.Scale = holder.Scale;
        if (problem is null && Vector3.Distance(pose.Scale, last.Scale) <= 1e-4f * last.Scale.Length()) pose.Scale = last.Scale;
        for (var index = 0; index < shapes.Length; index++)
        {
            var known = index < before.Length ? before[index] : null;
            var wrong = problem ?? shapes[index].Problem;
            try
            {
                if (wrong is not null) { }
                else if (colliders[index] is { IsDestroyed: false } collider && known is not null)
                    PhysicsAuthoring.Apply(collider, holder.Node, known, shapes[index], last, pose);
                else if (colliders[index] is null || shapes[index] != known)
                {
                    colliders[index] = PhysicsAuthoring.AddCollider(body, holder.Node, shapes[index], pose.Scale, pose.Position, pose.Rotation);
                    colliders[index]!.Part = index;
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                wrong = exception.Message;
            }
            if (wrong is not null)
            {
                colliders[index]?.Destroy();
                colliders[index] = null;
                if (problems[index] != wrong) Log.Write(LogLevel.Warning, $"Collider {index} of '{holder.Node.Name}' has no shape: {wrong}", new(LogTopic.Game, holder.Node));
            }
            problems[index] = wrong;
        }
        (holder.Shapes, holder.Colliders, holder.Problems, holder.ToBody) = (shapes, colliders, problems, toBody);
        if (problem is null) holder.Scale = pose.Scale;
    }
}
