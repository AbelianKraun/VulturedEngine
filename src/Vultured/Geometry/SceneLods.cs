using System.Numerics;

namespace Vultured;

/// <summary>
/// Picks the level of detail of every mesh of the loaded scenes, once a frame and before anything is drawn. A mesh has one
/// level in a frame: the finest that a camera asks for, which its shadows, mirrors and probes draw too.
/// </summary>
internal static class SceneLods
{
    // Kept between the frames, which choose on one thread.
    [ThreadStatic] private static List<Camera>? _cameras;
    /// <summary>
    /// Without <paramref name="views"/>, or with <paramref name="picture"/>, <paramref name="camera"/> draws too. The bias and
    /// the shadow setting come from the first scene, the active one.
    /// </summary>
    internal static void Choose(IReadOnlyList<Scene> scenes, Camera camera, ReadOnlySpan<View> views, QualityTier tier, bool picture = false)
    {
        var rendering = scenes[0].Rendering;
        var bias = rendering.LodBias * tier.LodBias;
        var cameras = _cameras ??= [];
        foreach (var view in views) cameras.Add(view.Camera);
        if (views.IsEmpty || picture) cameras.Add(camera);
        for (var index = 0; index < scenes.Count; index++) Visit(scenes[index].Root, cameras, bias, rendering.ShadowLodOffset);
        cameras.Clear();
    }

    private static void Visit(Node node, List<Camera> cameras, float bias, int shadowOffset)
    {
        if (!node.Visible) return;
        if (node.MeshRenderer is { Mesh: { Lods: { Count: > 0 } lods } mesh } renderer)
            renderer.ChooseLod(lods, renderer.ForcedLod is null ? Share(node, renderer, mesh, cameras) * bias * renderer.LodBias : 0, shadowOffset);
        var children = node.Children;
        for (var index = 0; index < children.Count; index++) Visit(children[index], cameras, bias, shadowOffset);
    }

    /// <summary>The largest share of a picture's height that the mesh takes up, in the pose it has when it is skinned.</summary>
    private static float Share(Node node, MeshRenderer renderer, Mesh mesh, List<Camera> cameras)
    {
        var world = node.WorldMatrix;
        var sphere = mesh.Bounds.Transform(world);
        if (renderer.Skin is { } pose && mesh.SkinBounds is { } bounds && bounds.RequiredJoints <= pose.JointMatrices.Length)
            sphere = bounds.Evaluate(pose.JointMatrices, renderer.SkinSpace?.WorldMatrix ?? world);
        var share = 0f;
        foreach (var camera in cameras) share = MathF.Max(share, MeshLods.Share(camera, sphere));
        return share;
    }
}
