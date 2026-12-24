namespace Vultured;

/// <summary>How a scene blends its transparent meshes. Set <see cref="SceneRendering.Transparency"/>, or <see cref="PostVolumeSettings.Transparency"/> for a place.</summary>
public enum TransparencyMode
{
    /// <summary>
    /// Farthest first, by the centre of each object. Exact while objects stay apart; panes that cross, or a large one
    /// around small ones, blend in the wrong order.
    /// </summary>
    Sorted,
    /// <summary>
    /// Every pixel averages the colours of its layers, the nearer and the more opaque ones counting more, so the order of
    /// the objects does not matter and crossing panes show no seam. One layer looks the same as sorted; several are an
    /// approximation, weakest for surfaces that are nearly opaque.
    /// </summary>
    WeightedBlended,
}

internal static class WeightedTransparency
{
    /// <summary>Whether a view averages its transparent layers. The debug views that recolour surfaces keep the sorted path.</summary>
    internal static bool Applies(TransparencyMode mode, DebugView view) =>
        mode == TransparencyMode.WeightedBlended && view is (DebugView.Lit or DebugView.LitWireframe);
}
