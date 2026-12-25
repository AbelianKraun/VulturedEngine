namespace Vultured.Splines;

/// <summary>Makes the mesh of a Spline path component.</summary>
internal static class PathMesh
{
    /// <param name="module">Reads the first mesh of a model, for <see cref="PathGeometry.Deform"/>.</param>
    public static MeshData? Build(PathSettings path, Func<string, MeshData?>? module)
    {
        if (path.Geometry == PathGeometry.None) return null;
        var spline = ScenePaths.Curve(path);
        if (path.Geometry == PathGeometry.Deform)
        {
            if (path.Module is null) throw new ArgumentException("Choose a GLB module to deform.");
            var part = module?.Invoke(path.Module) ?? throw new ArgumentException("The selected module has no triangle primitive.");
            var extent = part.Vertices.Max(vertex => vertex.Position.X) - part.Vertices.Min(vertex => vertex.Position.X);
            if (extent <= 1e-6f || spline.Length / extent * part.Vertices.Count > 250000)
                throw new ArgumentException("The GLB module has too little X extent for this spline length.");
            return SplineDeformer.Deform(spline, part, new DeformOptions { Fit = path.Fit });
        }
        var profile = path.Geometry switch
        {
            PathGeometry.Strip => ExtrusionProfile.Flat(path.Width),
            PathGeometry.Road => ExtrusionProfile.Road(path.Width),
            PathGeometry.Tube => ExtrusionProfile.Circle(path.Width * 0.5f),
            _ => throw new ArgumentException("Unknown spline geometry."),
        };
        var minimumSpacing = MathF.Min(path.Spacing, MathF.Max(0.1f, path.Spacing * 0.2f));
        if (spline.Length / (path.Adaptive ? minimumSpacing : path.Spacing) * profile.Points.Count > 250000)
            throw new ArgumentException("Increase spacing to keep the generated spline mesh below 250,000 vertices.");
        return SplineExtruder.Extrude(spline, profile, new ExtrudeOptions
        {
            Spacing = path.Spacing, Adaptive = path.Adaptive, MinSpacing = minimumSpacing, MetersPerV = path.MetersPerV,
            CapStart = path.Caps && path.Geometry != PathGeometry.Strip, CapEnd = path.Caps && path.Geometry != PathGeometry.Strip,
        });
    }
}
