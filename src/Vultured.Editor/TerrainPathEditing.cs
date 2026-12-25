using System.Numerics;
using Vultured.Splines;

namespace Vultured.Editor;

/// <summary>What the inspector, the scene view and the commands do to edit layers, roads, rivers and the points of splines.</summary>
internal static class TerrainPathEditing
{
    /// <summary>Why an edit layer takes no strokes that anybody would see, or null when it does. The base, for a null layer, always does.</summary>
    public static string? BrushProblem(LandscapeSettings settings, Guid? layer)
    {
        if (layer is not { } id) return null;
        var edit = settings.EditLayers![TerrainEditLayers.Find(settings.EditLayers, id)];
        if (edit.Kind != TerrainLayerKind.Sculpt) return $"The edit layer '{edit.Name}' makes its own ground. Select the base or a sculpt layer to paint or sculpt.";
        if (!edit.Enabled) return $"The edit layer '{edit.Name}' is turned off. Turn it on to paint or sculpt on it.";
        return edit.Opacity > 0 ? null : $"The edit layer '{edit.Name}' has no opacity. Raise it to paint or sculpt on it.";
    }

    /// <summary>The settings with a stroke painted on an edit layer, or on the base for null.</summary>
    public static LandscapeSettings Painted(LandscapeSettings settings, Guid? layer, LandscapeBrush brush)
    {
        if (layer is not { } id) return settings with { Brushes = [.. settings.Brushes ?? [], brush] };
        var edit = settings.EditLayers![TerrainEditLayers.Find(settings.EditLayers, id)];
        if (edit.Kind != TerrainLayerKind.Sculpt) throw new InvalidOperationException($"The edit layer '{edit.Name}' makes its own ground. Select the base or a sculpt layer to paint.");
        return settings with { EditLayers = TerrainEditLayers.Set(settings.EditLayers, edit with { Brushes = [.. edit.Brushes ?? [], brush] }) };
    }

    /// <summary>Adds a road or a river to a scene that is being edited: the node, and the layer that shapes the ground under it.</summary>
    /// <param name="material">The terrain material painted under it, or null.</param>
    public static (Node Node, TerrainEditLayer Layer) Create(Scene scene, TerrainSplineKind kind, string name, IReadOnlyList<Vector3> points, float width, float depth, int? material)
    {
        var settings = scene.Landscape ?? throw new InvalidOperationException("The scene has no terrain.");
        var node = TerrainPaths.Create(scene, name, points, width, kind);
        var layer = kind == TerrainSplineKind.Road ? TerrainEditLayer.Road(node, material) : TerrainEditLayer.River(node, depth, material);
        scene.Landscape = settings with { EditLayers = TerrainEditLayers.Add(settings.EditLayers, layer) };
        return (node, layer);
    }

    /// <summary>
    /// Puts places of the world on the ground: a road along it, and a river a little below it from its higher end down, so that
    /// the water never climbs.
    /// </summary>
    public static Vector3[] Drape(Heightfield field, IEnumerable<Vector2> places, TerrainSplineKind kind)
    {
        Vector3[] points = [.. places.Select(place => new Vector3(place.X, field.GetHeight(place.X, place.Y), place.Y))];
        if (kind == TerrainSplineKind.Road) return points;
        if (points[^1].Y > points[0].Y) Array.Reverse(points);
        var level = float.MaxValue;
        for (var i = 0; i < points.Length; i++) points[i].Y = level = MathF.Min(points[i].Y - 0.5f, level);
        return points;
    }

    /// <summary>The path with a control point added on the curve nearest to a place in the node's space, so that the curve hardly changes.</summary>
    public static (PathSettings Path, int Index) Insert(PathSettings path, Vector3 local)
    {
        var curve = ScenePaths.Curve(path);
        var at = curve.Project(local);
        var u = Math.Clamp(at.Parameter, 0, curve.MaxParameter);
        var index = Math.Min((int)u, curve.SegmentCount - 1) + 1;
        List<SplinePoint> points = [.. path.Points];
        points.Insert(index, new(at.Point, curve.GetRoll(u), curve.GetScale(u)));
        return (path with { Points = [.. points] }, index);
    }

    public static PathSettings Remove(PathSettings path, int index)
    {
        if (path.Points.Length <= (path.Closed ? 3 : 2)) throw new ArgumentException("The spline needs its last points. Remove the component instead.");
        List<SplinePoint> points = [.. path.Points];
        points.RemoveAt(index);
        return path with { Points = [.. points] };
    }

    public static PathSettings Set(PathSettings path, int index, SplinePoint point)
    {
        SplinePoint[] points = [.. path.Points];
        points[index] = point;
        return path with { Points = points };
    }
}
