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

#if !VULTURED_BROWSER
/// <summary>
/// The runtime half of the Mesh Renderer component: the GPU mesh and material a node draws. It exists while the node's
/// <see cref="NodeComponents.MeshRenderer"/> settings do. Loading resolves the setting keys into <see cref="Mesh"/> and
/// <see cref="Material"/>; a script can assign either at any time.
/// </summary>
public sealed class MeshRenderer
{
    private readonly Node _node;

    internal MeshRenderer(Node node) => _node = node;

    public Mesh? Mesh { get; set; }
    public Material? Material { get; set; }

    /// <summary>The component's serialized settings on the owning node.</summary>
    public MeshRendererSettings Settings
    {
        get => _node.Components?.MeshRenderer ?? new();
        set => _node.Components = (_node.Components ?? new()) with { MeshRenderer = value };
    }

    /// <summary>
    /// The cloth or soft body that draws its simulated surface in place of <see cref="Mesh"/> in Play mode, or Water
    /// when a Water component with the Mesh shape draws this mesh as water; null when the mesh is drawn as authored.
    /// <see cref="Mesh"/> and <see cref="Material"/> keep their authored values meanwhile.
    /// </summary>
    public SimulatedSurface? DrivenBy => Simulation?.Kind
        ?? (_node.Components?.Water is { Shape: WaterShape.Mesh } ? SimulatedSurface.Water : null);

    internal SkinPose? Skin { get; set; }
    internal Node? SkinSpace { get; set; }
    internal SurfaceSimulation? Simulation { get; set; }
}

/// <param name="WorldMesh">The simulated surface in world space, or null to draw nothing.</param>
/// <param name="Fallback">The material drawn when the renderer has none.</param>
internal sealed record SurfaceSimulation(SimulatedSurface Kind, Mesh? WorldMesh, Material? Fallback);
#endif
