using System.Numerics;
using Vultured.Physics;

namespace Vultured;

public sealed partial class SceneRuntime
{
    /// <summary>Gives the terrain's body the surfaces of the painted layers, when they name any.</summary>
    private void NameTerrain()
    {
        if (_terrainBody is { IsDestroyed: false, SurfaceAt: null } body && _scene.Landscape?.Layers?.Any(layer => layer.Surface is { Length: > 0 }) == true)
            body.SurfaceAt = TerrainSurface;
    }

    /// <summary>The surface of the layer that covers most of the ground at a point.</summary>
    private string? TerrainSurface(Vector3 point)
    {
        if (_application?.Renderer.Terrain is not { } terrain || _scene.Landscape?.Layers is not { } layers) return null;
        return LandscapeLayer.SurfaceOf(layers, terrain.Splat.Sample(point.X, point.Z));
    }

    /// <summary>What lies under a point, past the bodies of <paramref name="self"/>, on the bodies and the terrain.</summary>
    private SurfaceHit? ProbeSurface(Vector3 origin, float distance, Node self)
    {
        SurfaceHit? found = null;
        if (_physics is not null)
        {
            _physics.RaycastAll(new Ray(origin, -Vector3.UnitY), distance, _groundHits);
            foreach (var hit in _groundHits)
            {
                if (hit.Distance <= 0 || hit.Body.Owner is { } node && ConstrainedPose.IsWithin(node, self)) continue;
                found = hit;
                break;
            }
        }
        // A terrain without collision has no body to hit.
        return TerrainBelow(origin, distance) is { } land && land.Point.Y > (found?.Point.Y ?? float.NegativeInfinity) + 0.01f ? land : found;
    }

    private SurfaceHit? TerrainBelow(Vector3 origin, float distance) =>
        _application?.Renderer.Terrain is { } terrain && terrain.Heightfield.FindBelow(origin, distance, out var land, out var slope)
            ? new(_services.Surfaces.Types.Get(TerrainSurface(land)), null, land, slope) : null;
}
