using System.Numerics;

namespace Vultured;

/// <summary>Everything that can put a model into the picture: cameras, mirrors, the shadows of the sun and of lamps, and reflection probes.</summary>
internal sealed class AnimationViewers
{
    /// <summary>The lens at which <see cref="Animator.ViewDistance"/> is the plain distance.</summary>
    private static readonly float NormalLens = MathF.Tan(new Camera().FieldOfView / 2);

    private readonly record struct Eye(Vector3 Position, float Lens, float FixedDistance, Frustum View, Frustum Shadows);

    private readonly List<Eye> _eyes = [];
    private readonly List<BoundingSphere> _lamps = [];
    private readonly List<Vector3> _suns = [];
    private bool _everything;

    public void Clear()
    {
        _eyes.Clear();
        _lamps.Clear();
        _suns.Clear();
        _everything = false;
    }

    /// <summary>Every model counts as seen, as when rays reach what no camera sees. The distances stay.</summary>
    public void SeeEverything() => _everything = true;

    public void Add(Camera camera, float aspect, float shadowDistance)
    {
        var flat = camera.Projection == ProjectionMode.Orthographic;
        var lens = flat ? 1 : MathF.Max(1e-3f, MathF.Tan(camera.FieldOfView / 2) / NormalLens);
        var shadows = Copy(camera, MathF.Max(camera.Near * 1.01f, MathF.Min(camera.Far, shadowDistance)));
        _eyes.Add(new(camera.Position, lens, flat ? camera.OrthographicSize / NormalLens : -1, new(camera.ViewProjection(aspect)), new(shadows.ViewProjection(aspect))));
    }

    /// <summary>What <paramref name="cameras"/> see in the mirror on <paramref name="node"/>.</summary>
    public void AddMirror(Node node, float aspect, List<Camera> cameras)
    {
        if (!PlanarReflection.TryPlane(node.WorldMatrix, out var plane)) return;
        foreach (var camera in cameras)
        {
            if (camera.Projection == ProjectionMode.Perspective && Plane.DotCoordinate(plane, camera.Position) <= 0) continue;
            if (node.MeshRenderer?.Mesh is { } mesh && !new Frustum(camera.ViewProjection(aspect)).Intersects(mesh.Bounds.Transform(node.WorldMatrix))) continue;
            Add(PlanarReflection.Reflect(camera, plane), aspect, camera.Far);
        }
    }

    /// <summary>The way a light without a place shines, when it casts shadows.</summary>
    public void AddSun(Vector3 direction) => _suns.Add(direction);

    /// <summary>A lamp with shadows or a probe that sees everything within <paramref name="range"/>.</summary>
    public void AddLamp(Vector3 position, float range)
    {
        var sphere = new BoundingSphere(position, range);
        foreach (var eye in _eyes)
            if (eye.View.Intersects(sphere))
            {
                _lamps.Add(sphere);
                return;
            }
    }

    /// <summary>Whether any of it reaches <paramref name="sphere"/>, and how far away the nearest eye has it.</summary>
    public bool Sees(in BoundingSphere sphere, out float distance)
    {
        distance = float.PositiveInfinity;
        var seen = _everything;
        foreach (var eye in _eyes)
        {
            var apart = Vector3.Distance(eye.Position, sphere.Center);
            distance = MathF.Min(distance, eye.FixedDistance >= 0 ? eye.FixedDistance : apart * eye.Lens);
            // A shadow falls away from the sun: it is seen where the ball, drawn out along the light, meets the picture.
            seen = seen || eye.View.Intersects(sphere);
            for (var index = 0; index < _suns.Count && !seen; index++) seen = eye.Shadows.Reaches(sphere, _suns[index] * (apart + 1000));
        }
        for (var index = 0; index < _lamps.Count && !seen; index++)
            seen = Vector3.Distance(_lamps[index].Center, sphere.Center) <= _lamps[index].Radius + sphere.Radius;
        return seen;
    }

    private static Camera Copy(Camera source, float far) => new()
    {
        Position = source.Position, FieldOfView = source.FieldOfView, Projection = source.Projection, OrthographicSize = source.OrthographicSize,
        Near = source.Near, Far = far, ViewBasis = (source.Forward, source.Up),
    };
}
