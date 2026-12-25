using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>What the editor and its tools know about the Light 2D and Shadow caster 2D components: valid settings, the fields in use, and the edits of an outline.</summary>
internal static class Light2DEditing
{
    public static void Check(Light2DSettings settings, ProjectAssets assets)
    {
        settings.Validate();
        if (settings.Cookie is not { Length: > 0 } cookie) return;
        if (!ProjectAssets.IsImage(cookie)) throw new ArgumentException("Choose a PNG, JPEG, TGA, BMP or KTX2 image or an atlas in Assets for the 2D light.");
        if (!File.Exists(assets.TextureFile(cookie))) throw new FileNotFoundException($"The 2D light's image '{cookie}' was not found.");
    }

    /// <summary>Whether the current type or shape uses the field.</summary>
    public static bool Shows(string component, string name, JsonObject settings)
    {
        if (component == "shadowCaster2D")
            return name switch
            {
                "points" => Is("shape", nameof(ShadowCaster2DShape.Polygon)),
                "alphaThreshold" or "tolerance" => Is("shape", nameof(ShadowCaster2DShape.Sprite)),
                _ => true,
            };
        var type = Enum.Parse<Light2DType>(settings["type"]!.GetValue<string>());
        return name switch
        {
            "radius" or "falloff" => type is Light2DType.Point or Light2DType.Spot or Light2DType.Freeform,
            "innerRadius" => type is Light2DType.Point or Light2DType.Spot,
            "innerAngle" or "outerAngle" => type == Light2DType.Spot,
            "height" => type != Light2DType.Global && Is("blend", nameof(Light2DBlend.Multiply)),
            "points" => type == Light2DType.Freeform,
            "cookie" or "region" or "pixelsPerUnit" => type == Light2DType.Sprite,
            "castShadows" => type != Light2DType.Global,
            "shadowSoftness" or "shadowStrength" => type != Light2DType.Global && settings["castShadows"]?.GetValue<bool>() == true,
            _ => true,
        };

        bool Is(string field, string value) => settings[field]?.GetValue<string>() == value;
    }

    /// <summary>The shape a new caster starts with: what the node draws, or an outline of its own.</summary>
    public static JsonObject InitialCaster(Node node) => new()
    {
        ["shape"] = node.Components switch
        {
            { Sprite: not null } or { SpriteRig: not null } => nameof(ShadowCaster2DShape.Sprite),
            { Tilemap: not null } => nameof(ShadowCaster2DShape.Tilemap),
            _ => nameof(ShadowCaster2DShape.Polygon),
        },
    };

    /// <summary>What a caster needs and its node lacks, or null when it casts something.</summary>
    public static string? Missing(Node node, ShadowCaster2DSettings settings) => settings.Shape switch
    {
        ShadowCaster2DShape.Sprite when node.Components is not ({ Sprite: not null } or { SpriteRig: not null }) => "This node has no Sprite, so it casts no shadow. Choose Polygon to draw an outline.",
        ShadowCaster2DShape.Tilemap when node.Components?.Tilemap is null => "This node has no Tilemap, so it casts no shadow. Choose Polygon to draw an outline.",
        _ => null,
    };

    /// <summary>The caster with the largest outline of its sprite as corners to edit by hand.</summary>
    /// <exception cref="InvalidOperationException">It has no outline, or one with more corners than a polygon takes.</exception>
    public static ShadowCaster2DSettings ToPolygon(ShadowCaster2D caster)
    {
        var outline = caster.Outline.MaxBy(loop => MathF.Abs(SpriteOutline.Area(loop))) ?? throw new InvalidOperationException("The sprite has no opaque pixels to outline.");
        if (outline.Length > ShadowCaster2DSettings.MaxPoints)
            throw new InvalidOperationException($"The outline has {outline.Length} corners and a polygon takes {ShadowCaster2DSettings.MaxPoints}. Raise Tolerance for fewer.");
        return caster.Settings with { Shape = ShadowCaster2DShape.Polygon, Points = outline };
    }

    /// <summary>The layers after one is ticked or cleared, in the project's order; null when all of them are ticked.</summary>
    public static string[]? Toggle(string[]? names, IReadOnlyList<string> all, string layer)
    {
        var set = new HashSet<string>(names ?? all);
        if (!set.Remove(layer)) set.Add(layer);
        return all.All(set.Contains) ? null : [.. all.Where(set.Contains), .. set.Except(all)];
    }

    public static string Summary(string[]? names) => names switch
    {
        null => "All layers",
        [] => "None",
        { Length: <= 2 } => string.Join(", ", names),
        _ => $"{names.Length} layers",
    };

    /// <summary>
    /// The corner of <paramref name="points"/> within <paramref name="reach"/> of <paramref name="at"/>, or else the middle of
    /// an edge, where a drag adds a corner: Index is where the corner is or goes. Null away from both.
    /// </summary>
    public static (int Index, bool Added)? Pick(ReadOnlySpan<Vector2> points, Vector2 at, float reach)
    {
        (int, bool)? found = null;
        var nearest = reach * reach;
        for (var index = 0; index < points.Length; index++)
            if (Vector2.DistanceSquared(points[index], at) is var distance && distance <= nearest) (found, nearest) = ((index, false), distance);
        if (found is not null) return found;
        for (var index = 0; index < points.Length; index++)
        {
            var middle = (points[index] + points[(index + 1) % points.Length]) / 2;
            if (Vector2.DistanceSquared(middle, at) is var distance && distance <= nearest) (found, nearest) = ((index + 1, true), distance);
        }
        return found;
    }

    /// <summary>The outline with a corner moved to <paramref name="to"/>, or put there when it is a new one.</summary>
    public static Vector2[] Drag(Vector2[] points, (int Index, bool Added) handle, Vector2 to)
    {
        if (handle.Added) return [.. points[..handle.Index], to, .. points[handle.Index..]];
        Vector2[] moved = [.. points];
        moved[handle.Index] = to;
        return moved;
    }

    public static Vector2[] Without(Vector2[] points, int index) => [.. points[..index], .. points[(index + 1)..]];

    /// <summary>The outline the component on <paramref name="node"/> lets the user edit, or null when it takes none.</summary>
    public static Vector2[]? Points(Node node, string component) => component switch
    {
        "light2D" when node.Components?.Light2D is { Type: Light2DType.Freeform } light => light.Points,
        "shadowCaster2D" when node.Components?.ShadowCaster2D is { Shape: ShadowCaster2DShape.Polygon } caster => caster.Points,
        _ => null,
    };

    public static void SetPoints(Node node, string component, Vector2[] points)
    {
        var components = node.Components!;
        node.Components = component == "light2D" ? components with { Light2D = components.Light2D! with { Points = points } }
            : components with { ShadowCaster2D = components.ShadowCaster2D! with { Points = points } };
    }

    public static int MaxPoints(string component) => component == "light2D" ? Light2DSettings.MaxPoints : ShadowCaster2DSettings.MaxPoints;
}
