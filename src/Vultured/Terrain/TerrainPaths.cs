using System.Numerics;
using Vultured.Splines;

namespace Vultured;

/// <summary>Builds the node of a road or a river: a spline with the mesh that covers the ground its edit layer shapes.</summary>
internal static class TerrainPaths
{
    /// <summary>The mesh lies over the ground, and its UVs run along it: V grows by one for each width.</summary>
    /// <param name="points">Places in the world, on the surface of the road or the water.</param>
    /// <param name="material">Null draws a road in the grey of asphalt.</param>
    public static Node Create(Scene scene, string name, IReadOnlyList<Vector3> points, float width, TerrainSplineKind kind, Material? material = null)
    {
        var road = kind == TerrainSplineKind.Road;
        var node = scene.CreateSpline(name, points, new PathSettings
        {
            Level = true, Geometry = PathGeometry.Strip, Width = width, MetersPerV = width, Spacing = 1, Collision = road,
        }, material);
        node.Components = node.Components! with
        {
            Surface = road && material is null ? new() { BaseColor = new(0.055f, 0.055f, 0.06f, 1), Roughness = 0.85f } : null,
            Water = road ? null : new()
            {
                Shape = WaterShape.Mesh, Waves = WaterWaves.Flow, FlowAlong = true, CurrentSpeed = 1.5f, NormalTiling = 1, ShoreBlend = 0.25f, WetShore = 0.3f,
            },
        };
        return node;
    }
}
