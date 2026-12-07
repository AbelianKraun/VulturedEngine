using System.Numerics;

namespace Vultured;

/// <summary>
/// Position, rotation and scale relative to a parent. Every setter invalidates the owning node's
/// cached world matrix (and its descendants'), so a change cannot be missed.
/// </summary>
public sealed class Transform
{
    private readonly Node? _owner;
    private Vector3 _position;
    private Quaternion _rotation = Quaternion.Identity;
    private Vector3 _scale = Vector3.One;
    private Matrix4x4 _matrix = Matrix4x4.Identity;
    private bool _matrixDirty = true;

    public Transform() { }
    internal Transform(Node owner) => _owner = owner;

    public Vector3 Position { get => _position; set { _position = value; Changed(); } }
    public Quaternion Rotation { get => _rotation; set { _rotation = value; Changed(); } }
    public Vector3 Scale { get => _scale; set { _scale = value; Changed(); } }

    public Matrix4x4 Matrix
    {
        get
        {
            if (_matrixDirty)
            {
                _matrix = Matrix4x4.CreateScale(_scale) * Matrix4x4.CreateFromQuaternion(_rotation) * Matrix4x4.CreateTranslation(_position);
                _matrixDirty = false;
            }
            return _matrix;
        }
    }

    private void Changed()
    {
        _matrixDirty = true;
        _owner?.InvalidateWorld();
    }
}

/// <summary>A node in the scene tree. It is drawn when its Mesh Renderer has both a mesh and a material.</summary>
public sealed class Node
{
    private readonly List<Node> _children = [];
    private Matrix4x4 _world = Matrix4x4.Identity;

    // Invariant: a dirty node's descendants are dirty too, so invalidation can stop at a dirty node.
    private bool _worldDirty = true;

    public Node(string name = "Node")
    {
        Name = name;
        Transform = new Transform(this);
    }

#if !VULTURED_BROWSER
    /// <summary>A node with a Mesh Renderer that draws <paramref name="mesh"/> with <paramref name="material"/>.</summary>
    public Node(string name, Mesh? mesh, Material? material) : this(name) => AddMeshRenderer(mesh, material);
#endif

    public string Name { get; set; }
    public Guid Id { get; internal set; } = Guid.NewGuid();
    public List<string> Behaviours { get; } = [];
    private NodeComponents? _components;
    public NodeComponents? Components
    {
        get => _components;
        set
        {
            _components = value;
#if !VULTURED_BROWSER
            if (value?.MeshRenderer is null) _meshRenderer = null;
#endif
        }
    }
#if !VULTURED_BROWSER
    private MeshRenderer? _meshRenderer;

    /// <summary>The Mesh Renderer component's mesh and material, present while <see cref="NodeComponents.MeshRenderer"/> is.</summary>
    public MeshRenderer? MeshRenderer => _components?.MeshRenderer is null ? null : _meshRenderer ??= new(this);

    /// <summary>Adds a Mesh Renderer, or keeps the existing one, and assigns <paramref name="mesh"/> and <paramref name="material"/> to it.</summary>
    public MeshRenderer AddMeshRenderer(Mesh? mesh = null, Material? material = null)
    {
        if (_components?.MeshRenderer is null) Components = (_components ?? new()) with { MeshRenderer = new() };
        var renderer = MeshRenderer!;
        renderer.Mesh = mesh;
        renderer.Material = material;
        return renderer;
    }
#endif
    internal ElectricArcState? ArcState { get; set; }
    public ElectricArcSettings? ElectricArc
    {
        get => Components?.ElectricArc;
        set
        {
            if (value is null && ElectricArc is null) return;
            var updated = (Components ?? new NodeComponents()) with { ElectricArc = value };
            Components = updated == new NodeComponents() ? null : updated;
            if (value is null) ArcState = null;
        }
    }
#if !VULTURED_BROWSER
    /// <summary>Runtime textures for this node's decal. Overrides its authored texture keys.</summary>
    public DecalMaterial? DecalMaterial { get; set; }
    /// <summary>A caller-owned image that overrides the projector's authored image key.</summary>
    public Texture? ProjectorImage { get; set; }
    /// <summary>A player opened through App.Videos. While bound, its presented frame takes precedence over the still image.</summary>
    public VideoPlayer? ProjectorVideo { get; set; }
#endif
    public ProjectorSettings? Projector
    {
        get => Components?.Projector;
        set
        {
            var updated = (Components ?? new NodeComponents()) with { Projector = value };
            Components = updated == new NodeComponents() ? null : updated;
#if !VULTURED_BROWSER
            if (value is null)
            {
                ProjectorImage = null;
                ProjectorVideo = null;
            }
#endif
        }
    }
    public MirrorPlane? Mirror
    {
        get => Components?.Mirror;
        set
        {
            var updated = (Components ?? new NodeComponents()) with { Mirror = value };
            Components = updated == new NodeComponents() ? null : updated;
        }
    }
    public Transform Transform { get; }
    internal bool Transient { get; set; }
    internal PrefabLink? Prefab { get; set; }
    public bool Visible { get; set; } = true;
    public uint LayerMask { get; set; } = 1;
    public string? Tag { get; set; }
    public Node? Parent { get; private set; }
    public IReadOnlyList<Node> Children => _children;

    /// <summary>How many times the world matrix was recomputed; lets tests prove the cache is used.</summary>
    internal int WorldRecomputeCount { get; private set; }

    public Matrix4x4 WorldMatrix
    {
        get
        {
            if (_worldDirty)
            {
                _world = Parent is null ? Transform.Matrix : Transform.Matrix * Parent.WorldMatrix;
                _worldDirty = false;
                WorldRecomputeCount++;
            }
            return _world;
        }
    }

    internal void InvalidateWorld()
    {
        if (_worldDirty) return;
        _worldDirty = true;
        foreach (var child in _children) child.InvalidateWorld();
    }

    public Node Add(Node child) => Insert(_children.Count, child);

    /// <summary>Moves <paramref name="child"/> under this node at <paramref name="index"/>, clamped to the child count.</summary>
    public Node Insert(int index, Node child)
    {
        for (var ancestor = this; ancestor is not null; ancestor = ancestor.Parent)
            if (ReferenceEquals(ancestor, child))
                throw new InvalidOperationException($"Adding '{child.Name}' under '{Name}' would create a cycle.");

        child.Parent?._children.Remove(child);
        child.Parent = this;
        _children.Insert(Math.Clamp(index, 0, _children.Count), child);
        child.InvalidateWorld();
        return child;
    }

    public void Remove(Node child)
    {
        if (!_children.Remove(child)) return;
        child.Parent = null;
        child.InvalidateWorld();
    }

    /// <summary>Depth-first search of this node and its descendants.</summary>
    public Node? Find(string name)
    {
        if (Name == name) return this;
        foreach (var child in _children)
            if (child.Find(name) is { } found)
                return found;
        return null;
    }

#if !VULTURED_BROWSER
    internal void Collect(List<RenderItem> items, Scene scene)
    {
        if (!Visible) return;
        if (MeshRenderer is { } renderer)
        {
            var simulation = renderer.Simulation;
            var mesh = simulation is null ? renderer.Mesh : simulation.WorldMesh;
            var material = renderer.Material ?? simulation?.Fallback;
            if (mesh is not null && material is not null)
                items.Add(new RenderItem(mesh, material, simulation is not null ? Matrix4x4.Identity : renderer.SkinSpace?.WorldMatrix ?? WorldMatrix)
                {
                    Skin = simulation is null ? renderer.Skin : null, LayerMask = LayerMask, MotionKey = this,
                    RayMask = renderer.Settings.RayMask, BakeScene = scene,
                });
        }
        foreach (var child in _children) child.Collect(items, scene);
    }
#endif
}

/// <summary>Everything a frame needs: the node tree, the camera and the lighting.</summary>
public sealed partial class Scene
{
    public Node Root { get; } = new("Root");
    public SceneBakeSettings Baking { get; set; } = new();
    public NavigationService Navigation { get; } = new();
    public OcclusionBake? Occlusion { get; set; }
    public LightmapBake? Lightmaps { get; set; }
    public OcclusionBake? ActiveOcclusion => Baking.OcclusionEnabled ? Occlusion : null;
    public LightmapBake? ActiveLightmaps => Baking.LightmapsEnabled ? Lightmaps : null;
    public int OcclusionCulled { get; internal set; }
    public Camera Camera { get; set; } = new();
    /// <summary>When populated, replaces the implicit full-window view of <see cref="Camera"/>.</summary>
    public List<View> Views { get; } = [];
    /// <summary>Maximum planar reflection captures per frame, shared by all mirrors.</summary>
    public int MirrorBudget { get; set; } = 3;
    public Lighting Lighting { get; set; } = Lighting.Default;
    /// <summary>Exposure, post-processing, fog, screen-space lighting, outlines, sky and custom passes for this scene.</summary>
    public SceneRendering Rendering { get; set; } = new();
    /// <summary>Starts the scene's game UI with <see cref="Ui.Theme.Light"/> instead of the dark theme.</summary>
    public bool LightUiTheme { get; set; }
    /// <summary>Optional ocean created by Application for this scene.</summary>
    public OceanSettings? Ocean { get; set; }
    public LandscapeSettings? Landscape { get; set; }
    private GrassSettings? _proceduralGrass;
    internal bool OverridesProceduralGrass { get; private set; }

    /// <summary>Terrain grass settings. Authored landscapes persist these settings in the scene file.</summary>
    public GrassSettings? Grass
    {
        get => Landscape is { } landscape ? landscape.Grass : _proceduralGrass;
        set
        {
            if (Landscape is { } landscape)
            {
                if (landscape.Grass != value) Landscape = landscape with { Grass = value };
            }
            else
            {
                _proceduralGrass = value;
                OverridesProceduralGrass = true;
            }
        }
    }

    /// <summary>Runtime contact volumes attached to scene nodes. Remove an entry to let its trail recover.</summary>
    public Dictionary<Node, GrassInteraction> GrassInteractions { get; } = [];
    public WeatherSystem? Weather { get; set; }

    internal static IEnumerable<Node> AuthoredNodes(Node root)
    {
        yield return root;
        foreach (var child in root.Children)
            if (!child.Transient)
                foreach (var node in AuthoredNodes(child))
                    yield return node;
    }

    /// <summary>Point, spot and rectangular lights together are limited to <see cref="Renderer.MaxLights"/>; the rest are ignored.</summary>
    public List<PointLight> PointLights { get; } = [];

    public List<SpotLight> SpotLights { get; } = [];

    /// <summary>Rectangular area lights; they count towards <see cref="Renderer.MaxLights"/> too.</summary>
    public List<RectLight> RectLights { get; } = [];

    /// <summary>Particle sources, drawn after the transparent meshes.</summary>
    public List<ParticleEmitter> Emitters { get; } = [];

    /// <summary>World-space ribbons drawn in the effects pass. Call Update on each emitter to track its source.</summary>
    public List<Splines.TrailEmitter> Trails { get; } = [];

#if VULTURED_BROWSER
    internal int DecalBudget { get; set; } = DecalSettings.DefaultBudget;
#else
    public DecalPool Decals { get; } = new();
    internal int DecalBudget { get => Decals.Budget; set => Decals.Budget = value; }
#endif
    public bool DecalsEnabled { get; set; } = true;

    /// <summary>Raymarched flames, drawn before the particles. Application advances and draws them each frame.</summary>
    public List<VolumetricFlame> Flames { get; } = [];

    /// <summary>
    /// Empties the scene: removes every node under <see cref="Root"/>, every light, emitter and flame, and restores the
    /// default lighting and rendering settings. The camera stays. Meshes, materials, textures and custom passes belong to
    /// whoever created them.
    /// </summary>
    public void Clear()
    {
        for (var i = Root.Children.Count - 1; i >= 0; i--) Root.Remove(Root.Children[i]);
        PointLights.Clear();
        SpotLights.Clear();
        RectLights.Clear();
        Emitters.Clear();
        Trails.Clear();
#if !VULTURED_BROWSER
        Decals.Clear();
#endif
        DecalBudget = DecalSettings.DefaultBudget;
        DecalsEnabled = true;
        Flames.Clear();
#if !VULTURED_BROWSER
        WorldTexts.Clear();
#endif
        Views.Clear();
        MirrorBudget = 3;
        Lighting = Lighting.Default;
        Rendering = new();
        Baking = new();
        Navigation.Clear();
        Occlusion = null;
        Lightmaps = null;
        OcclusionCulled = 0;
        LightUiTheme = false;
        Ocean = null;
        Landscape = null;
        _proceduralGrass = null;
        OverridesProceduralGrass = false;
        GrassInteractions.Clear();
        Weather = null;
    }
#if !VULTURED_BROWSER
    /// <summary>Text anchored to nodes, drawn after the other HDR scene content.</summary>
    public List<WorldText> WorldTexts { get; } = [];

#endif
    /// <summary>Advances every flame to <paramref name="time"/> seconds and refreshes the lights they drive.</summary>
    public void UpdateFlames(float time)
    {
        foreach (var flame in Flames)
        {
            flame.Update(time);
            if (flame.LightIndex >= 0 && flame.LightIndex < PointLights.Count)
                PointLights[flame.LightIndex] = flame.CreateLight();
        }
    }

    public void UpdateEmitters(float deltaSeconds)
    {
        foreach (var emitter in Emitters) emitter.Update(deltaSeconds);
    }

    /// <summary>Adds a projector node to this scene. Assign null to Node.Projector to remove the component.</summary>
    public Node CreateProjector(string name, ProjectorSettings settings) =>
        Root.Add(new Node(name) { Projector = settings });

#if !VULTURED_BROWSER
    internal Func<string, bool, Texture?>? ResolveSceneTexture { get; set; }

    internal Texture? ResolveProjectorImage(Node node) =>
        Live(node.ProjectorVideo?.Texture) ?? Live(node.ProjectorImage)
        ?? (node.Projector?.Image is { Length: > 0 } key ? Live(ResolveSceneTexture?.Invoke(key, false)) : null);

    private static Texture? Live(Texture? texture) => texture is { IsDisposed: false } ? texture : null;

    internal void CollectProjectors(List<ProjectorInstance> destination) => CollectProjectors(Root, destination);

    private void CollectProjectors(Node node, List<ProjectorInstance> destination)
    {
        if (!node.Visible) return;
        if (node.Projector is { Enabled: true, Intensity: > 0 } settings)
        {
            var source = ResolveProjectorImage(node);
            if ((source is not null || string.IsNullOrEmpty(settings.Image) && node.ProjectorVideo is not { IsDisposed: false })
                && ProjectorProjection.TryCreate(node.WorldMatrix, settings,
                    source is null ? 1 : (float)source.Width / source.Height, out var projection))
                destination.Add(new ProjectorInstance(projection, settings, source, node.LayerMask));
        }
        foreach (var child in node.Children) CollectProjectors(child, destination);
    }

    internal void CollectDecals(List<DecalInstance> destination)
    {
        if (!DecalsEnabled) return;
        CollectNodeDecals(Root, destination);
        Decals.Collect(destination);
    }

    private void CollectNodeDecals(Node node, List<DecalInstance> destination)
    {
        if (!node.Visible) return;
        if (node.Components?.Decal is { Enabled: true } settings)
        {
            var material = node.DecalMaterial ?? new DecalMaterial(
                settings.AlbedoTexture is { } albedo ? ResolveSceneTexture?.Invoke(albedo, false) : null,
                settings.NormalTexture is { } normal ? ResolveSceneTexture?.Invoke(normal, true) : null);
            if (node.DecalMaterial is not null || settings.AlbedoTexture is null || material.Albedo is not null)
                destination.Add(new DecalInstance(node.WorldMatrix, material, settings));
        }
        foreach (var child in node.Children) CollectNodeDecals(child, destination);
    }

    /// <summary>Fills <paramref name="items"/> with the visible drawable nodes, sorted to minimise state changes.</summary>
    public void CollectRenderItems(List<RenderItem> items) => CollectRenderItems(items, []);

    internal void CollectRenderItems(List<RenderItem> items, IReadOnlyList<Scene> additive)
    {
        items.Clear();
        Root.Collect(items, this);
        foreach (var scene in additive) scene.Root.Collect(items, scene);
        items.Sort(static (a, b) =>
        {
            var byMaterial = a.Material.SortKey.CompareTo(b.Material.SortKey);
            return byMaterial != 0 ? byMaterial : a.Mesh.SortKey.CompareTo(b.Mesh.SortKey);
        });
    }
#endif

}
