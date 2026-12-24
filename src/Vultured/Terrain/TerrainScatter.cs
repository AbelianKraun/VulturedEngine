using System.Numerics;

namespace Vultured;

/// <summary>Spacing and scale are measured before applying the source node's own transform.</summary>
public sealed record ScatterBrush(int Seed = 7, float Spacing = 3, float Density = 0.75f,
    float MaxSlopeDegrees = 35, float MinScale = 0.8f, float MaxScale = 1.3f, bool AlignToNormal = false)
{
    public void Validate()
    {
        if (!float.IsFinite(Spacing) || Spacing <= 0) throw new ArgumentOutOfRangeException(nameof(Spacing));
        if (Density is not (>= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(Density));
        if (MaxSlopeDegrees is not (>= 0 and <= 90)) throw new ArgumentOutOfRangeException(nameof(MaxSlopeDegrees));
        if (!float.IsFinite(MinScale) || MinScale <= 0) throw new ArgumentOutOfRangeException(nameof(MinScale));
        if (!float.IsFinite(MaxScale) || MaxScale < MinScale) throw new ArgumentOutOfRangeException(nameof(MaxScale));
    }
}

public sealed partial class Scene
{
    /// <summary>
    /// Stamp detached prefab instances or script-created nodes onto the ground. The seeded pattern is anchored
    /// to the field so overlapping strokes paint the same spots regardless of mouse speed.
    /// </summary>
    public Node[] PaintScatter(Heightfield field, Vector2 center, float radius, string group, Func<Node> create,
        ScatterBrush? brush = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(create);
        CheckStamp(center, radius, group);
        brush ??= Landscape?.Scatter ?? new();
        brush.Validate();
        var step = brush.Spacing;
        if (radius / step > 32 || field.WorldSize / step > 10_000_000)
            throw new ArgumentException("Use a smaller brush or increase scatter spacing.");
        var reach = radius + step;
        var occupied = new PointGrid(center - new Vector2(reach), reach * 2, step);
        foreach (var existing in Root.Children)
        {
            if (existing.ScatterGroup is null) continue;
            var position = existing.Transform.Position;
            var point = new Vector2(position.X, position.Z);
            if (Vector2.DistanceSquared(point, center) <= reach * reach) occupied.Add(point);
        }

        var normalLimit = MathF.Cos(brush.MaxSlopeDegrees * MathF.PI / 180);
        var bounds = new Vector2(field.WorldSize);
        var min = Vector2.Max(Vector2.Zero, center - new Vector2(radius) - field.Origin) / step;
        var max = Vector2.Min(bounds, center + new Vector2(radius) - field.Origin) / step;
        if (min.X > max.X || min.Y > max.Y) return [];
        var placed = new List<Node>();
        var seen = new HashSet<Node>();
        for (var z = (int)min.Y; z <= (int)max.Y; z++)
        for (var x = (int)min.X; x <= (int)max.X; x++)
        {
            var random = new Random(unchecked(brush.Seed ^ (x * 73856093) ^ (z * 19349663)));
            if (random.NextSingle() >= brush.Density) continue;
            var p = field.Origin + new Vector2(x + random.NextSingle(), z + random.NextSingle()) * step;
            if (p.X > field.Origin.X + field.WorldSize || p.Y > field.Origin.Y + field.WorldSize ||
                Vector2.DistanceSquared(p, center) > radius * radius || field.Holes.Contains(p.X, p.Y) || occupied.AnyWithin(p, step)) continue;
            var normal = field.GetNormal(p.X, p.Y);
            if (normal.Y < normalLimit) continue;
            var node = create();
            if (node is null || node.Parent is not null || node == Root || !seen.Add(node))
                throw new InvalidOperationException("A scatter factory must return a new detached node.");
            var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, random.NextSingle() * MathF.Tau);
            var tilt = brush.AlignToNormal
                ? Quaternion.Normalize(new Quaternion(Vector3.Cross(Vector3.UnitY, normal), 1 + normal.Y))
                : Quaternion.Identity;
            node.ScatterGroup = group;
            node.Transform.Position = new(p.X, field.GetHeight(p.X, p.Y), p.Y);
            node.Transform.Rotation = Quaternion.Normalize(tilt * yaw * node.Transform.Rotation);
            node.Transform.Scale *= float.Lerp(brush.MinScale, brush.MaxScale, random.NextSingle());
            occupied.Add(p);
            placed.Add(node);
        }
        foreach (var node in placed) Root.Add(node);
        return [.. placed];
    }

    /// <summary>Erase only painted roots of the requested group, leaving hand-placed nodes untouched.</summary>
    public int EraseScatter(Vector2 center, float radius, string group)
    {
        CheckStamp(center, radius, group);
        var removed = 0;
        for (var i = Root.Children.Count - 1; i >= 0; i--)
        {
            var node = Root.Children[i];
            if (node.ScatterGroup != group) continue;
            var position = node.Transform.Position;
            if (Vector2.DistanceSquared(new(position.X, position.Z), center) > radius * radius) continue;
            Root.Remove(node);
            removed++;
        }
        return removed;
    }

    private static void CheckStamp(Vector2 center, float radius, string group)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        if (!float.IsFinite(radius) || radius <= 0) throw new ArgumentOutOfRangeException(nameof(radius));
        if (!float.IsFinite(center.X) || !float.IsFinite(center.Y)) throw new ArgumentOutOfRangeException(nameof(center));
    }
}
