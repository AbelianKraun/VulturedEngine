namespace Vultured;

/// <summary>The serialized half of the Mesh Renderer component: what a node draws, by asset key.</summary>
public sealed record MeshRendererSettings
{
    /// <summary>Mesh asset key, such as <c>builtin:Cube</c> or <c>glb:Models/crate.glb#0</c>. Loading resolves it.</summary>
    public string? Mesh { get; init; }

    /// <summary>Material asset key, such as <c>builtin:Default</c> or <c>material:Materials/rust.material.json</c>.</summary>
    public string? Material { get; init; }

    /// <summary>Visibility bits for hardware ray queries. Zero leaves the mesh out of ray-traced effects.</summary>
    public byte RayMask { get; init; } = byte.MaxValue;
}

/// <summary>A component that replaces the authored mesh with a simulated surface while it runs.</summary>
public enum SimulatedSurface { Cloth, SoftBody, Water }

/// <summary>
/// The runtime half of the Mesh Renderer component: the GPU mesh and material a node draws. It exists while the node's
/// <see cref="NodeComponents.MeshRenderer"/> settings do. Loading resolves the setting keys into <see cref="Mesh"/> and
/// <see cref="Material"/>; a script can assign either at any time.
/// </summary>
public sealed class MeshRenderer
{
    private readonly Node _node;

    internal MeshRenderer(Node node) => _node = node;

#if VULTURED_BROWSER
    private Mesh? _mesh;
    private Material? _material;
    private string? _meshKey, _materialKey;
    private bool _meshResolved, _materialResolved;

    /// <summary>Resolves a mesh key of the game package for a node; set by the browser player.</summary>
    internal static Func<Node, string, Mesh?>? ResolveMesh { get; set; }

    /// <summary>Resolves a material key of the game package, or a material a script of the node's scene registered; set by the browser player.</summary>
    internal static Func<Node, string, Material?>? ResolveMaterial { get; set; }

    /// <summary>
    /// The mesh this node draws. The browser resolves the settings' key when it is first read, and again whenever the
    /// key changes, so a key a script writes into the settings also draws; an assigned mesh holds until then.
    /// </summary>
    public Mesh? Mesh
    {
        get => Resolve(Settings.Mesh, ref _mesh, ref _meshKey, ref _meshResolved, ResolveMesh);
        set => (_mesh, _meshKey, _meshResolved) = (value, Settings.Mesh, true);
    }

    /// <summary>The material this node draws, resolved from the settings' key as <see cref="Mesh"/> is.</summary>
    public Material? Material
    {
        get => Resolve(Settings.Material, ref _material, ref _materialKey, ref _materialResolved, ResolveMaterial);
        set => (_material, _materialKey, _materialResolved) = (value, Settings.Material, true);
    }

    private T? Resolve<T>(string? key, ref T? value, ref string? resolvedKey, ref bool resolved, Func<Node, string, T?>? resolve)
        where T : class
    {
        if (resolved && key == resolvedKey) return value;
        (value, resolvedKey, resolved) = (key is null ? null : resolve?.Invoke(_node, key), key, true);
        return value;
    }
#else
    public Mesh? Mesh { get; set; }
    public Material? Material { get; set; }
#endif

    /// <summary>Takes the mesh and material of another node's renderer, with the same settings on both.</summary>
    internal void CopyFrom(MeshRenderer source)
    {
#if VULTURED_BROWSER
        (_mesh, _meshKey, _meshResolved) = (source._mesh, source._meshKey, source._meshResolved);
        (_material, _materialKey, _materialResolved) = (source._material, source._materialKey, source._materialResolved);
#else
        (Mesh, Material) = (source.Mesh, source.Material);
#endif
    }

    /// <summary>The component's serialized settings on the owning node.</summary>
    public MeshRendererSettings Settings
    {
        get => _node.Components?.MeshRenderer ?? new();
        set => _node.Components = (_node.Components ?? new()) with { MeshRenderer = value };
    }

    /// <summary>
    /// The cloth or soft body that draws its simulated surface in place of <see cref="Mesh"/> in Play mode, or Water
    /// when a Water component with the Mesh shape draws this mesh as water; null when the mesh is drawn as authored.
    /// <see cref="Mesh"/> and <see cref="Material"/> keep their authored values meanwhile. The browser has no cloth or
    /// soft bodies, so there it is Water or null.
    /// </summary>
    public SimulatedSurface? DrivenBy =>
#if !VULTURED_BROWSER
        Simulation?.Kind ??
#endif
        (_node.Components?.Water is { Shape: WaterShape.Mesh } ? SimulatedSurface.Water : null);

    internal SkinPose? Skin { get; set; }
    internal Node? SkinSpace { get; set; }
#if !VULTURED_BROWSER
    internal SurfaceSimulation? Simulation { get; set; }
#endif
}
#if !VULTURED_BROWSER

/// <param name="WorldMesh">The simulated surface in world space, or null to draw nothing.</param>
/// <param name="Fallback">The material drawn when the renderer has none.</param>
internal sealed record SurfaceSimulation(SimulatedSurface Kind, Mesh? WorldMesh, Material? Fallback);
#endif
