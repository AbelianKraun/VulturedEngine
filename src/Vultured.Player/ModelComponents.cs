using System.Numerics;

namespace Vultured.Player;

/// <summary>The components a model's import settings give its nodes when it is added to a scene.</summary>
internal static class ModelComponents
{
    /// <summary>Adds colliders, cameras and lights to the hierarchy <see cref="ModelHierarchy.CreateHierarchy"/> made.</summary>
    public static void Add(ImportedModel model, Node group)
    {
        var nodes = ModelHierarchy.Match(model, group);
        var colliders = model.Settings?.Collider ?? ModelCollider.None;
        var oneBody = colliders != ModelCollider.None && model.Settings!.OneBody;
        for (var id = 0; id < nodes.Length; id++)
        {
            if (nodes[id] is not { } node) continue;
            var source = model.Nodes[id];
            // A skinned mesh moves with its bones, which a body of its own would not follow.
            if (colliders != ModelCollider.None && ModelHierarchy.TakesCollider(source))
                foreach (var (part, primitive) in ModelHierarchy.Parts(model, id, node).Zip(model.Meshes[source.Mesh].Primitives))
                {
                    var shape = Shape(colliders, primitive.Bounds);
                    part.Components = oneBody ? part.Components! with { Colliders = new() { Shapes = [shape] } }
                        : part.Components! with { Body = shape.To(new() { Motion = BodyMotion.Static }) };
                    if (oneBody) group.Components = (group.Components ?? new()) with { Body = new() { Motion = BodyMotion.Static, Shape = BodyShape.None } };
                }
            if (source.Camera >= 0) node.Components = (node.Components ?? new()) with { Camera = Camera(model.Cameras[source.Camera]) };
            if (source.Light >= 0) node.Components = Light(node.Components ?? new(), model.Lights[source.Light]);
        }
    }

    public static AnimatorSettings Animator(ImportedModel model, string asset)
    {
        var settings = model.Settings;
        var first = model.Animations.Count == 0 ? null : settings?.Clips?.FirstOrDefault(clip => clip.Name == model.Animations[0].Name);
        return new()
        {
            Asset = asset,
            ClipIndex = model.Animations.Count == 0 ? -1 : 0,
            RootMotion = first?.RootMotion == true ? RootMotionMode.Node : RootMotionMode.Off,
            RootMotionVertical = first?.RootMotionVertical ?? false,
            RootBone = settings?.RootBone,
        };
    }

    private static ColliderSettings Shape(ModelCollider collider, Aabb bounds) => new()
    {
        Shape = collider switch
        {
            ModelCollider.Convex => BodyShape.ConvexMesh,
            ModelCollider.Mesh => BodyShape.TriangleMesh,
            ModelCollider.ConvexPieces => BodyShape.ConvexPieces,
            _ => BodyShape.Box,
        },
        // A flat mesh still needs a box with some depth.
        BoxSize = collider == ModelCollider.Box ? Vector3.Max(bounds.Max - bounds.Min, new(0.001f)) : Vector3.One,
        Offset = collider == ModelCollider.Box ? (bounds.Min + bounds.Max) / 2 : Vector3.Zero,
    };

    private static CameraSettings Camera(ImportedCamera camera) => new()
    {
        Projection = camera.FieldOfView > 0 ? ProjectionMode.Perspective : ProjectionMode.Orthographic,
        FieldOfView = camera.FieldOfView > 0 ? camera.FieldOfView : MathF.PI / 3,
        OrthographicSize = camera.OrthographicSize > 0 ? camera.OrthographicSize : 5,
        Near = camera.Near > 0 ? camera.Near : 0.01f,
        Far = camera.Far,
    };

    /// <summary>
    /// The light's component. The file's candela and lux are the engine's brightness. A light with no range gets the one where
    /// it has faded to a hundredth of a lux.
    /// </summary>
    private static NodeComponents Light(NodeComponents components, ImportedLight light)
    {
        var range = light.Range > 0 ? light.Range : Math.Clamp(MathF.Sqrt(light.Intensity * 100), 1, 100);
        return light.Type switch
        {
            LightType.Directional => components with { DirectionalLight = new() { Color = light.Color, Intensity = light.Intensity } },
            LightType.Spot => components with
            {
                SpotLight = new() { Color = light.Color, Intensity = light.Intensity, Range = range, InnerAngle = light.InnerAngle, OuterAngle = MathF.Min(light.OuterAngle, 1.55f) },
            },
            _ => components with { PointLight = new() { Color = light.Color, Intensity = light.Intensity, Range = range } },
        };
    }
}
