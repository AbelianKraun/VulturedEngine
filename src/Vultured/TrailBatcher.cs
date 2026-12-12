using System.Numerics;
using System.Runtime.InteropServices;
using Vultured.Splines;

namespace Vultured;

/// <summary>One trail's ribbon in <see cref="TrailBatcher.Vertices"/>: a triangle strip of <see cref="Count"/> vertices from <see cref="First"/>.</summary>
internal readonly record struct TrailBatch(int First, int Count, bool Additive, float Softness, Texture? Texture);

/// <summary>
/// Builds a frame's trail ribbons for drawing, for the desktop <c>TrailRenderer</c> and the web player alike. Every trail's
/// ribbon goes into one vertex list, drawn as one triangle strip per trail. Alpha trails come first, back to front by the
/// view depth of their middle; additive ones add up in any order, so they follow in list order.
/// </summary>
internal sealed class TrailBatcher
{
    private readonly List<TrailVertex> _vertices = [];
    private readonly List<(TrailBatch Batch, float Depth)> _sorted = [];
    private readonly List<TrailBatch> _batches = [];

    public ReadOnlySpan<TrailVertex> Vertices => CollectionsMarshal.AsSpan(_vertices);
    public IReadOnlyList<TrailBatch> Batches => _batches;

    /// <summary>Builds every trail seen from <paramref name="camera"/>. Returns the vertex count.</summary>
    public int Prepare(Camera camera, ReadOnlySpan<TrailEmitter> trails)
    {
        _vertices.Clear();
        _sorted.Clear();
        _batches.Clear();
        Vector3? viewNormal = camera.Projection == ProjectionMode.Orthographic ? -camera.Forward : null;
        var eye = camera.Position;
        var forward = camera.Forward;
        foreach (var trail in trails)
        {
            var count = trail.Build(eye, viewNormal);
            if (count == 0) continue;
            var vertices = CollectionsMarshal.AsSpan(trail.Vertices);
            var middle = count / 4 * 2;
            var center = (vertices[middle].Position + vertices[middle + 1].Position) * 0.5f;
            var batch = new TrailBatch(_vertices.Count, count, trail.Blend == ParticleBlend.Additive, trail.SoftnessDistance,
                trail.DrawnTexture);
            _sorted.Add((batch, Vector3.Dot(center - eye, forward)));
            _vertices.AddRange(vertices);
        }
        _sorted.Sort(static (a, b) =>
        {
            var blend = a.Batch.Additive.CompareTo(b.Batch.Additive);
            if (blend != 0) return blend;
            var depth = a.Batch.Additive ? 0 : b.Depth.CompareTo(a.Depth);
            return depth != 0 ? depth : a.Batch.First.CompareTo(b.Batch.First);
        });
        foreach (var (batch, _) in _sorted) _batches.Add(batch);
        return _vertices.Count;
    }
}
