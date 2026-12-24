namespace Vultured;

/// <summary>
/// What the picture shows in place of the lit scene, to inspect it: set <see cref="SceneRendering.DebugView"/> or
/// <see cref="View.DebugView"/>. The browser player supports the ones docs/WEB.md lists and draws the lit scene for the others.
/// </summary>
public enum DebugView
{
    /// <summary>The normal picture. The debug views cost nothing while it is on.</summary>
    Lit,
    /// <summary>Base colour and emission without light, fog or tone mapping.</summary>
    Unlit,
    /// <summary>The edges of every triangle, without surfaces.</summary>
    Wireframe,
    /// <summary>The lit scene with the edges of its triangles over it.</summary>
    LitWireframe,
    /// <summary>World normals after normal mapping: X, Y and Z from -1 to 1 as red, green and blue.</summary>
    Normals,
    /// <summary>Roughness, from black at 0 to white at 1.</summary>
    Roughness,
    /// <summary>Metallic, from black at 0 to white at 1.</summary>
    Metallic,
    /// <summary>The material's occlusion times the screen-space ambient occlusion, when the scene has that on.</summary>
    AmbientOcclusion,
    /// <summary>Distance from the camera on a logarithmic scale: black at the near plane, white at the far one.</summary>
    Depth,
    /// <summary>Screen motion of opaque surfaces since the last frame: hue is direction, brightness length, full at 32 pixels.</summary>
    MotionVectors,
    /// <summary>All the light on surfaces made neutral grey: no textures, metal or emission.</summary>
    LightingOnly,
    /// <summary>The sun shadow cascade of each pixel, nearest first: red, green, blue, yellow; darker in shadow, grey beyond the shadow distance.</summary>
    ShadowCascades,
    /// <summary>How many times each pixel is shaded: every layer adds light. Includes particles, trails and flames.</summary>
    Overdraw,
    /// <summary>The mip level the base texture is read at, from blue (0, full size) to red (8 and up). Grey without a texture.</summary>
    MipLevel,
    /// <summary>Texels of the base texture per metre, from blue (16) over green (256) to red (4096). Grey without a texture.</summary>
    TexelDensity,
    /// <summary>Texels of the baked lightmap per metre, from blue (1) to red (128). Grey without a lightmap.</summary>
    LightmapDensity,
    /// <summary>Point, spot and area lights and projectors that reach each pixel, from blue (1) to red (8 and up). Dark without any.</summary>
    LightComplexity,
    /// <summary>How deep the marks in snow, mud and sand are, from blue to red (15 cm), and their raised rims in white; see <see cref="Scene.GroundMarks"/>.</summary>
    GroundMarks,
    /// <summary>The level of detail each mesh is drawn with: blue for the full mesh, then cyan, green, yellow and red. Grey for a mesh without levels.</summary>
    MeshLod,
    /// <summary>
    /// The mip level a streamed base texture has against the one the pixel wants: green when they match, yellow to red the more
    /// levels are missing, cyan to blue where finer ones are loaded than the pixel shows. Grey for a texture that stays whole.
    /// </summary>
    TextureStreaming,
}

/// <summary>What the renderers and the command lines share about <see cref="DebugView"/>.</summary>
internal static class DebugViews
{
    /// <summary>Every name, for messages and tool descriptions.</summary>
    internal static string Names { get; } = string.Join(", ", Enum.GetNames<DebugView>());

    /// <summary>
    /// Whether the view shows a value of the surfaces. Those views have no sky, particles, outlines, lens effects,
    /// exposure or tone mapping, so a value reaches the screen as it is.
    /// </summary>
    internal static bool ShowsData(this DebugView view) =>
        view is not (DebugView.Lit or DebugView.LitWireframe or DebugView.LightingOnly);

    /// <summary>What a view shows, or the window when <paramref name="view"/> is null: the run's own choice, then the view's, then the scene's.</summary>
    internal static DebugView Resolve(DebugView? forced, View? view, SceneRendering scene) => forced ?? view?.DebugView ?? scene.DebugView;

    /// <summary>Whether the shaders need the mip level a streamed texture starts at.</summary>
    internal static bool ReadsTextures(this DebugView view) => view is DebugView.MipLevel or DebugView.TexelDensity or DebugView.TextureStreaming;

    /// <summary>How a view of data reaches the screen: as it is.</summary>
    internal static readonly PostProcessSettings DataPicture = new() { ToneMapping = ToneMapping.Neutral, Fxaa = false };

    /// <summary>What the browser player draws: the views its shaders have from values they already compute, and the lit scene for the others.</summary>
    internal static DebugView ForBrowser(this DebugView view) => view is DebugView.Unlit or DebugView.Normals or DebugView.Roughness
        or DebugView.Metallic or DebugView.AmbientOcclusion or DebugView.Depth or DebugView.LightingOnly or DebugView.LightComplexity or DebugView.GroundMarks
        or DebugView.MeshLod
            ? view : DebugView.Lit;

    /// <summary>Reads a name in any case, with or without dashes: LitWireframe, lit-wireframe.</summary>
    internal static DebugView Parse(string text) =>
        Enum.TryParse<DebugView>(text.Replace("-", "").Replace("_", ""), ignoreCase: true, out var view) && Enum.IsDefined(view)
            ? view : throw new ArgumentException($"Unknown debug view '{text}'. Use one of {Names}.");
}
