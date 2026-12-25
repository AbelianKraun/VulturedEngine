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

    /// <summary>
    /// The rotation that turns the forward axis (local -Z) to <paramref name="forward"/> and keeps local +Y as close to
    /// <paramref name="up"/> (world +Y by default) as it can. Straight up or down falls back to world -Z as up.
    /// </summary>
    public static Quaternion LookRotation(Vector3 forward, Vector3? up = null)
    {
        var z = -Vector3.Normalize(forward);
        var reference = up ?? Vector3.UnitY;
        if (MathF.Abs(Vector3.Dot(Vector3.Normalize(reference), z)) > 0.9999f) reference = -Vector3.UnitZ;
        var x = Vector3.Normalize(Vector3.Cross(reference, z));
        var y = Vector3.Cross(z, x);
        var basis = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis));
    }
}

/// <summary>A node in the scene tree. It is drawn when its Mesh Renderer has both a mesh and a material.</summary>
public sealed class Node
{
    private static long _edits;

    /// <summary>
    /// Grows whenever any node gains or loses a child, or gets other components, another name or another ID. What was found by walking a
    /// tree is still right while it stands.
    /// </summary>
    internal static long Edits => Volatile.Read(ref _edits);
    /// <summary>As <see cref="Edits"/>, for this node and everything below it.</summary>
    internal long BranchEdits { get; private set; }

    internal void CountEdit()
    {
        Interlocked.Increment(ref _edits);
        for (var node = this; node is not null; node = node.Parent) node.BranchEdits++;
    }

    private readonly List<Node> _children = [];
    private Matrix4x4 _world = Matrix4x4.Identity;

    // Invariant: a dirty node's descendants are dirty too, so invalidation can stop at a dirty node.
    private bool _worldDirty = true;

    public Node(string name = "Node")
    {
        Name = name;
        Transform = new Transform(this);
    }

    /// <summary>A node with a Mesh Renderer that draws <paramref name="mesh"/> with <paramref name="material"/>.</summary>
    public Node(string name, Mesh? mesh, Material? material) : this(name) => AddMeshRenderer(mesh, material);

    public string Name
    {
        get;
        set
        {
            field = value;
            CountEdit();
        }
    }

    public Guid Id
    {
        get;
        internal set
        {
            field = value;
            CountEdit();
        }
    } = Guid.NewGuid();
    /// <summary>The node is a new object since the last frame drawn, so where it was then is not its motion.</summary>
    internal bool MotionCut { get; set; }
    public List<string> Behaviours { get; } = [];
    /// <summary>Saved script field values by behaviour type and field name. See <see cref="Vultured.BehaviourFields"/>.</summary>
    internal Dictionary<string, System.Text.Json.Nodes.JsonObject>? BehaviourFields { get; set; }
    private NodeComponents? _components;
    private NodeRuntime? _runtime;
    public NodeComponents? Components
    {
        get => _components;
        set
        {
            _components = value;
            CountEdit();
            _runtime?.Prune(value);
        }
    }

    /// <summary>The runtime halves of this node's components, created as they are first needed.</summary>
    internal NodeRuntime Runtime => _runtime ??= new(this);

    /// <summary>The Mesh Renderer component's mesh and material, present while <see cref="NodeComponents.MeshRenderer"/> is.</summary>
    public MeshRenderer? MeshRenderer => Runtime.MeshRenderer;

    /// <summary>Adds a Mesh Renderer, or keeps the existing one, and assigns <paramref name="mesh"/> and <paramref name="material"/> to it.</summary>
    public MeshRenderer AddMeshRenderer(Mesh? mesh = null, Material? material = null)
    {
        if (_components?.MeshRenderer is null) Components = (_components ?? new()) with { MeshRenderer = new() };
        var renderer = MeshRenderer!;
        renderer.Mesh = mesh;
        renderer.Material = material;
        return renderer;
    }
    public ElectricArcSettings? ElectricArc
    {
        get => Components?.ElectricArc;
        set
        {
            if (value is null && ElectricArc is null) return;
            var updated = (Components ?? new NodeComponents()) with { ElectricArc = value };
            Components = updated == new NodeComponents() ? null : updated;
        }
    }
    public ProjectorSettings? Projector
    {
        get => Components?.Projector;
        set
        {
            var updated = (Components ?? new NodeComponents()) with { Projector = value };
            Components = updated == new NodeComponents() ? null : updated;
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

    /// <summary>What spring bones added to the transform of this node, until they take it back.</summary>
    internal NodeSwing? Swing { get; set; }
    /// <summary>The position and rotation that scripts, tweens and the scene gave the node, without the swing of spring bones.</summary>
    internal (Vector3 Position, Quaternion Rotation) OwnPose => Swing?.Without(Transform) ?? (Transform.Position, Transform.Rotation);
    internal bool Transient { get; set; }
    internal PrefabLink? Prefab { get; set; }
    private string? _prefabSource;

    /// <summary>
    /// The prefab this node is the root of an instance of, as its path under <c>Assets/</c> or the name it was registered
    /// with. Null for any other node, the ones inside an instance included: see <see cref="PrefabRoot"/>.
    /// </summary>
    public string? PrefabSource
    {
        get => Prefab?.Asset ?? _prefabSource;
        internal set => _prefabSource = value;
    }

    /// <summary>Whether this node is the root of a prefab instance, placed in the editor or spawned by a script.</summary>
    public bool IsPrefabInstance => PrefabSource is not null;

    /// <summary>The root of the innermost prefab instance this node is in, itself included, or null.</summary>
    public Node? PrefabRoot
    {
        get
        {
            var node = this;
            while (node is { IsPrefabInstance: false }) node = node.Parent;
            return node;
        }
    }

    /// <summary>False too while a road or river of the terrain's <see cref="LandscapeSettings.EditLayers"/> clears a placed object away.</summary>
    public bool Visible { get => ShownByAuthor && !Cleared; set => ShownByAuthor = value; }

    /// <summary><see cref="Visible"/> as the scene and its scripts set it.</summary>
    internal bool ShownByAuthor { get; private set; } = true;

    /// <summary>An edit layer of the terrain keeps the ground clear here. Never saved: it follows from the layers.</summary>
    internal bool Cleared
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            // The browser keeps lists of what is solid until a node changes.
            CountEdit();
        }
    }

    /// <summary>Whether this node and every ancestor are <see cref="Visible"/>.</summary>
    internal bool VisibleInHierarchy
    {
        get
        {
            for (var current = this; current is not null; current = current.Parent)
                if (!current.Visible) return false;
            return true;
        }
    }

    public uint LayerMask { get; set; } = 1;
    public string? Tag { get; set; }
    /// <summary>Identifies roots placed with the terrain brush. Null leaves a hand-placed node untouched by erasing.</summary>
    public string? ScatterGroup { get; internal set; }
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

        if (child.Parent is { } before)
        {
            before._children.Remove(child);
            before.CountEdit();
        }
        child.Parent = this;
        _children.Insert(Math.Clamp(index, 0, _children.Count), child);
        CountEdit();
        child.InvalidateWorld();
        return child;
    }

    public void Remove(Node child)
    {
        if (!_children.Remove(child)) return;
        child.Parent = null;
        CountEdit();
        child.InvalidateWorld();
    }

    /// <summary>
    /// Turns the node so its forward axis (local -Z), which lights and cameras point along, faces
    /// <paramref name="target"/> in world space, with world +Y as up. Does nothing when the target is the node's position.
    /// </summary>
    public void LookAt(Vector3 target) => PointAlong(target - WorldMatrix.Translation);

    /// <summary>Turns the node so its forward axis (local -Z) points along the world <paramref name="direction"/>, with world +Y as up.</summary>
    public void PointAlong(Vector3 direction)
    {
        if (direction.LengthSquared() < 1e-12f) return;
        var world = Transform.LookRotation(direction);
        Transform.Rotation = Parent is { } parent && Matrix4x4.Decompose(parent.WorldMatrix, out _, out var parentRotation, out _)
            ? Quaternion.Normalize(Quaternion.Inverse(parentRotation) * world) : world;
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

    /// <summary>The pieces of its Breakable component are drawn in place of its mesh.</summary>
    internal bool IsInPieces => Components?.Breakable is not null && Runtime.Breakable!.ShowsPieces;

#if !VULTURED_BROWSER
    internal void Collect(List<RenderItem> items, Scene scene)
    {
        if (!Visible) return;
        // A Water component with the Mesh shape draws this mesh as water instead.
        var canvas = Components?.WorldCanvas is null ? null : Runtime.WorldCanvas;
        if (canvas is { Material: { } picture, Quad: { } quad })
            items.Add(new RenderItem(quad, picture, WorldMatrix) { LayerMask = LayerMask, LightChannels = LightChannels.Of(this), MotionKey = canvas });
        if (MeshRenderer is { } renderer && Components?.Water is not { Shape: WaterShape.Mesh } && !IsInPieces)
        {
            var simulation = renderer.Simulation;
            var cable = simulation is null && Components?.Cable is not null ? Runtime.Cable : null;
            var mesh = cable is not null ? cable.Draw(scene.Cables.Alpha) : simulation is null ? renderer.Mesh : simulation.WorldMesh;
            var screen = canvas?.MeshMaterial;
            var material = screen ?? renderer.Material ?? simulation?.Fallback;
            // A script may swap in a mesh the skin does not fit; that mesh draws unskinned at the node.
            var skin = simulation is null && renderer.Skin is { } pose && mesh?.Skin is { } geometry
                && geometry.Bounds.RequiredJoints <= pose.JointMatrices.Length ? pose : null;
            var morph = simulation is null && cable is null ? renderer.RefreshMorphs() : null;
            if (mesh is not null && material is not null)
                items.Add(new RenderItem(mesh, material.DrawMaterial, simulation is not null || cable is not null ? Matrix4x4.Identity
                    : skin is not null ? renderer.SkinSpace?.WorldMatrix ?? WorldMatrix : WorldMatrix)
                {
                    Source = material, Overrides = screen is null ? renderer.Overrides : null,
                    Swapped = screen is null ? renderer.SwappedFor(material, scene) : null,
                    Parameters = screen is null ? renderer.ParametersFor(scene) : null,
                    Skin = skin, Morph = morph, LayerMask = LayerMask, LightChannels = LightChannels.Of(this), MotionKey = this,
                    RayMask = renderer.Settings.RayMask, GroundMarks = renderer.GroundMarks, BakeScene = scene, Lod = renderer.Lod, ShadowLod = renderer.ShadowLod,
                    LayerSurface = simulation is null && Components?.DynamicLayers is not null ? Runtime.DynamicLayers : null,
                });
        }
        foreach (var child in _children) child.Collect(items, scene);
    }
#endif
}

/// <summary>Everything a frame needs: the node tree (with its lights and cameras) and the environment.</summary>
public sealed partial class Scene
{
    public Node Root { get; } = new("Root");
    public SceneBakeSettings Baking { get; set; } = new();
    public NavigationService Navigation { get; } = new();
    public OcclusionBake? Occlusion { get; set; }
    public LightmapBake? Lightmaps { get; set; }
    /// <summary>The baked pictures of the Reflection probes. Probes without one take theirs when the scene is first drawn.</summary>
    public ReflectionBake? Reflections { get; set; }
    public OcclusionBake? ActiveOcclusion => Baking.OcclusionEnabled ? Occlusion : null;
    public LightmapBake? ActiveLightmaps => Baking.LightmapsEnabled ? Lightmaps : null;
    public int OcclusionCulled { get; internal set; }
    private readonly Camera _noCamera = new();

    /// <summary>The first node in tree order whose Camera component is marked <see cref="CameraSettings.Main"/>, or null.</summary>
    public Node? MainCameraNode => FindMainCamera(Root);

    /// <summary>
    /// The scene's view: the camera of <see cref="MainCameraNode"/>. Its pose is that node's world transform and its lens
    /// the node's Camera settings, so moving the camera moves the node and the other way round. A scene without a main
    /// camera returns a free default camera.
    /// </summary>
    public Camera MainCamera => MainCameraNode?.Runtime.Camera ?? _noCamera;

    /// <summary>
    /// Shows the scene's Virtual camera components through <see cref="MainCamera"/>: which one is live, the blends between
    /// them and the shake. Its <see cref="CameraDirector.Settings"/> are saved with the scene.
    /// </summary>
    public CameraDirector Cameras { get; } = new();

    /// <summary>
    /// The node whose Directional light drives the sun: the first visible one in hierarchy order. Other directional
    /// lights are ignored, since the renderer draws one sun.
    /// </summary>
    public Node? SunNode => FindSun(Root);

    private static Node? FindSun(Node node)
    {
        if (!node.Visible) return null;
        if (node.Components?.DirectionalLight is not null) return node;
        foreach (var child in node.Children)
            if (FindSun(child) is { } found)
                return found;
        return null;
    }

    private static Node? FindMainCamera(Node node)
    {
        if (node.Components?.Camera is { Main: true }) return node;
        foreach (var child in node.Children)
            if (FindMainCamera(child) is { } found)
                return found;
        return null;
    }

    /// <summary>When populated, replaces the implicit full-window view of <see cref="MainCamera"/>.</summary>
    public List<View> Views { get; } = [];
    /// <summary>Maximum planar reflection captures per frame, shared by all mirrors.</summary>
    public int MirrorBudget { get; set; } = 3;
    public Lighting Lighting { get; set; } = Lighting.Default;
    /// <summary>Exposure, post-processing, fog, screen-space lighting, outlines, sky and custom passes for this scene.</summary>
    public SceneRendering Rendering { get; set; } = new();
    /// <summary>Starts the scene's game UI with <see cref="Ui.Theme.Light"/> instead of the dark theme.</summary>
    public bool LightUiTheme { get; set; }
    public LandscapeSettings? Landscape { get; set; }
    internal static readonly Vector2 DefaultGravity2D = new(0, -9.81f);
    /// <summary>Acceleration of the scene's 2D bodies in m/s². A change takes effect in the next step. Zero suits games seen from above.</summary>
    public Vector2 Gravity2D { get; set; } = DefaultGravity2D;
    /// <summary>What plays when bodies with a <see cref="SurfaceType"/> meet. Scripts reach the sounds and types through <c>App.Surfaces</c>.</summary>
    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public SurfaceEffectSettings SurfaceEffects
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            field = value;
        }
    } = SurfaceEffectSettings.Default;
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
    /// <summary>The weather of the scene, or null for a scene without one.</summary>
    public WeatherSystem? Weather
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field?.Attach(null);
            field = value;
            value?.Attach(this);
        }
    }

    internal static IEnumerable<Node> AuthoredNodes(Node root)
    {
        yield return root;
        foreach (var child in root.Children)
            if (!child.Transient)
                foreach (var node in AuthoredNodes(child))
                    yield return node;
    }

    /// <summary>Particle sources, drawn after the transparent meshes.</summary>
    public List<ParticleEmitter> Emitters { get; } = [];

    /// <summary>World-space ribbons drawn in the effects pass. Call Update on each emitter to track its source.</summary>
    public List<Splines.TrailEmitter> Trails { get; } = [];

    /// <summary>Temporary decals, such as impacts, drawn with the Decal components while <see cref="DecalsEnabled"/>.</summary>
    public DecalPool Decals { get; } = new();
    internal int DecalBudget { get => Decals.Budget; set => Decals.Budget = value; }
    public bool DecalsEnabled { get; set; } = true;

    /// <summary>Raymarched flames, drawn before the particles. Application advances and draws them each frame.</summary>
    public List<VolumetricFlame> Flames { get; } = [];

    /// <summary>
    /// Empties the scene: removes every node under <see cref="Root"/> (lights and cameras included), every emitter and
    /// flame, and restores the default lighting and rendering settings. Meshes, materials, textures and custom passes
    /// belong to whoever created them.
    /// </summary>
    public void Clear()
    {
        for (var i = Root.Children.Count - 1; i >= 0; i--) Root.Remove(Root.Children[i]);
        Emitters.Clear();
        Trails.Clear();
        Decals.Clear();
        DecalBudget = DecalSettings.DefaultBudget;
        DecalsEnabled = true;
        Flames.Clear();
        WorldTexts.Clear();
        Views.Clear();
        MirrorBudget = 3;
        Lighting = Lighting.Default;
        Rendering = new();
        ExposureMeter.Reset();
        Baking = new();
        Navigation.Clear();
        Cameras.Clear();
        Occlusion = null;
        Lightmaps = null;
        Reflections = null;
        OcclusionCulled = 0;
        TileSeconds = 0;
        LightUiTheme = false;
        Landscape = null;
        DebrisBudget = DefaultDebrisBudget;
        Gravity2D = DefaultGravity2D;
        SurfaceEffects = SurfaceEffectSettings.Default;
        Wind.Clear();
        GroundMarks.Reset();
        Timeline = null;
        StreamingZones = [];
        _proceduralGrass = null;
        OverridesProceduralGrass = false;
        GrassInteractions.Clear();
        Weather = null;
        Fluids = new();
    }
    /// <summary>Text anchored to nodes, drawn after the other HDR scene content.</summary>
    public List<WorldText> WorldTexts { get; } = [];

    /// <summary>Advances every flame to <paramref name="time"/> seconds; the point light each one drives follows its flicker.</summary>
    public void UpdateFlames(float time)
    {
        foreach (var flame in Flames) flame.Update(time);
    }

    public void UpdateEmitters(float deltaSeconds)
    {
        ForceZones.Refresh(Root, Wind);
        Wind.Refresh();
        foreach (var emitter in Emitters)
        {
            emitter.Wind = Wind;
            emitter.Zones = ForceZones.AffectParticles ? ForceZones.Items : [];
            emitter.Update(deltaSeconds);
        }
    }

    /// <summary>The visible Force zone components, collected each frame and before each physics step.</summary>
    internal ForceZones ForceZones { get; } = new();

    /// <summary>
    /// Adds a node with a Post volume under <see cref="Root"/>. Remove the node, or the component, to remove it;
    /// <c>App.GetPostVolume(node)</c> changes it.
    /// </summary>
    public Node CreatePostVolume(string name, Vector3 position, PostVolumeSettings settings)
    {
        settings.Validate();
        return Root.Add(Placed(name, position, Quaternion.Identity, new() { PostVolume = settings }));
    }

    /// <summary>
    /// Adds a node with a Weather region under <see cref="Root"/>, which counts while the scene has <see cref="Weather"/>.
    /// Remove the node, or the component, to remove it; <c>App.GetWeatherRegion(node)</c> changes it.
    /// </summary>
    public Node CreateWeatherRegion(string name, Vector3 position, WeatherRegionSettings settings)
    {
        settings.Validate();
        return Root.Add(Placed(name, position, Quaternion.Identity, new() { WeatherRegion = settings }));
    }

    /// <summary>
    /// Adds a node with a Reflection probe under <see cref="Root"/>, which takes its picture from <paramref name="position"/>.
    /// Remove the node, or the component, to remove it; <c>App.GetReflectionProbe(node)</c> changes it.
    /// </summary>
    public Node CreateReflectionProbe(string name, Vector3 position, ReflectionProbeSettings settings)
    {
        settings.Validate();
        return Root.Add(Placed(name, position, Quaternion.Identity, new() { ReflectionProbe = settings }));
    }

    /// <summary>The marks feet, wheels, bodies and scripts leave in snow, mud and sand.</summary>
    public SceneGroundMarks GroundMarks => field ??= new(this);

    /// <summary>What automatic exposure measured and adapted to for the main camera.</summary>
    public ExposureMeter ExposureMeter { get; } = new();

    /// <summary>The scenes drawn together with this one and itself, the active one first; the host sets it each frame.</summary>
    internal IReadOnlyList<Scene>? LoadedWith { get; set; }

    /// <summary>Adds a node with a Point light under <see cref="Root"/>. Remove the node, or the component, to remove the light.</summary>
    public Node CreatePointLight(string name, Vector3 position, PointLightSettings settings) =>
        Root.Add(Placed(name, position, Quaternion.Identity, new() { PointLight = settings }));

    /// <summary>Adds a node with a Spot light under <see cref="Root"/>, at <paramref name="position"/> and shining along <paramref name="direction"/>.</summary>
    public Node CreateSpotLight(string name, Vector3 position, Vector3 direction, SpotLightSettings settings) =>
        Root.Add(Placed(name, position, Transform.LookRotation(direction), new() { SpotLight = settings }));

    /// <summary>Adds a node with an Area light under <see cref="Root"/>. The light faces the node's local -Z; see <see cref="AreaLightSettings"/>.</summary>
    public Node CreateAreaLight(string name, Vector3 position, Quaternion rotation, AreaLightSettings settings) =>
        Root.Add(Placed(name, position, rotation, new() { AreaLight = settings }));

    /// <summary>Adds a node with a Directional light, shining along <paramref name="direction"/>, under <see cref="Root"/>.</summary>
    public Node CreateSun(Vector3 direction, DirectionalLightSettings settings, string name = "Sun") =>
        Root.Add(Placed(name, Vector3.Zero, Transform.LookRotation(direction), new() { DirectionalLight = settings }));

    /// <summary>
    /// Adds a node with a Camera under <see cref="Root"/>, at <paramref name="position"/> and looking at
    /// <paramref name="target"/>. Mark the settings <see cref="CameraSettings.Main"/> to make it the scene's view.
    /// </summary>
    public Node CreateCamera(string name, Vector3 position, Vector3 target, CameraSettings settings) =>
        Root.Add(Placed(name, position, Transform.LookRotation(target - position), new() { Camera = settings }));

    /// <summary>Adds a node with a Sprite under <see cref="Root"/>. Remove the node, or the component, to remove the sprite.</summary>
    public Node CreateSprite(string name, Vector3 position, SpriteSettings settings) =>
        Root.Add(Placed(name, position, Quaternion.Identity, new() { Sprite = settings }));

    /// <summary>
    /// Adds a node with a Virtual camera under <see cref="Root"/>, at <paramref name="position"/> and looking along the
    /// world's -Z until its settings say otherwise. <see cref="Cameras"/> shows it while its priority is the highest.
    /// </summary>
    public Node CreateVirtualCamera(string name, Vector3 position, VirtualCameraSettings settings)
    {
        settings.Validate();
        return Root.Add(Placed(name, position, Quaternion.Identity, new() { VirtualCamera = settings }));
    }

    /// <summary>
    /// Adds a node with a Tilemap under <see cref="Root"/>. Remove the node, or the component, to remove the map. In a scene
    /// that is already running use <c>App.Spawn</c>, which also gives the solid tiles their colliders.
    /// </summary>
    public Node CreateTilemap(string name, Vector3 position, TilemapSettings settings) =>
        Root.Add(Placed(name, position, Quaternion.Identity, new() { Tilemap = settings }));

    /// <summary>
    /// Adds a node with a Rigid body 2D under <see cref="Root"/>, turned by <paramref name="angle"/> radians, and with a
    /// sprite when <paramref name="sprite"/> is given. It takes part from the next physics step, also in a running scene.
    /// </summary>
    public Node CreateBody2D(string name, Vector3 position, RigidBody2DSettings settings, SpriteSettings? sprite = null, float angle = 0)
    {
        if (settings.Problem is { } problem) throw new ArgumentException(problem, nameof(settings));
        return Root.Add(Placed(name, position, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle), new() { RigidBody2D = settings, Sprite = sprite }));
    }

    private static Node Placed(string name, Vector3 position, Quaternion rotation, NodeComponents components)
    {
        var node = new Node(name) { Components = components };
        node.Transform.Position = position;
        node.Transform.Rotation = rotation;
        return node;
    }

    /// <summary>Adds a projector node to this scene. Assign null to Node.Projector to remove the component.</summary>
    public Node CreateProjector(string name, ProjectorSettings settings) =>
        Root.Add(new Node(name) { Projector = settings });

    /// <summary>Loads a texture by key for a light's cookie or image; the second argument asks for a normal map.</summary>
    internal Func<string, bool, Texture?>? ResolveSceneTexture { get; set; }
    /// <summary>Loads a texture parameter of a custom shader, as colour or data by its import settings.</summary>
    internal Func<string, Texture?>? ResolveShaderTexture { get; set; }
    /// <summary>Loads the tileset of a tilemap by its asset key.</summary>
    internal Func<string, Tileset?>? ResolveTileset { get; set; }
    /// <summary>Loads a surface type by its asset key.</summary>
    internal Func<string, SurfaceType?>? ResolveSurfaceType { get; set; }
    /// <summary>Loads a weather profile by its asset key.</summary>
    internal Func<string, WeatherProfile?>? ResolveWeatherProfile { get; set; }
    /// <summary>Loads a point light's cube cookie by its six image keys joined by ';'.</summary>
    internal Func<string, CubeTexture?>? ResolveSceneCube { get; set; }
    /// <summary>Loads a light's photometric profile by its asset key; the same key gives the same profile.</summary>
    internal Func<string, LightProfile?>? ResolveSceneProfile { get; set; }
#if !VULTURED_BROWSER
    /// <summary>Loads a linear (not sRGB) texture by key, such as a water flow or normal map.</summary>
    internal Func<string, Texture?>? ResolveLinearSceneTexture { get; set; }

    internal Texture? ResolveProjectorImage(Node node) =>
        Live(node.Runtime.Projector?.Video?.Texture) ?? Live(node.Runtime.Projector?.Image)
        ?? (node.Projector?.Image is { Length: > 0 } key ? Live(ResolveSceneTexture?.Invoke(key, false)) : null);

    private static Texture? Live(Texture? texture) => texture is { IsDisposed: false } ? texture : null;

    internal void CollectProjectors(List<ProjectorInstance> destination) => CollectProjectors(Root, destination);

    private void CollectProjectors(Node node, List<ProjectorInstance> destination)
    {
        if (!node.Visible) return;
        if (node.Projector is { Enabled: true, Intensity: > 0 } settings)
        {
            var source = ResolveProjectorImage(node);
            if ((source is not null || string.IsNullOrEmpty(settings.Image) && node.Runtime.Projector?.Video is not { IsDisposed: false })
                && ProjectorProjection.TryCreate(node.WorldMatrix, settings,
                    source is null ? 1 : (float)source.Width / source.Height, out var projection))
                destination.Add(new ProjectorInstance(projection, settings, source, node.LayerMask));
        }
        foreach (var child in node.Children) CollectProjectors(child, destination);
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
            var order = a.Material.SortKey.CompareTo(b.Material.SortKey);
            if (order == 0) order = a.Material.InstanceId.CompareTo(b.Material.InstanceId);
            if (order == 0) order = a.Mesh.SortKey.CompareTo(b.Mesh.SortKey);
            if (order == 0) order = a.Lod.CompareTo(b.Lod);
            return order != 0 || ReferenceEquals(a.Swapped, b.Swapped) ? order : SwapKey(a).CompareTo(SwapKey(b));

            static int SwapKey(in RenderItem item) => item.Swapped?.Maps.GetHashCode() ?? 0;
        });
    }
#endif

    /// <summary>The project's sorting layers for sprites, shared by the scenes of a running game.</summary>
    public SortingLayers SortingLayers { get; internal set; } = new();

    /// <summary>Appends the visible sprites in tree order, with their textures and geometry up to date.</summary>
    internal void CollectSprites(List<SpriteItem> destination) => CollectSprites(Root, destination);

    private void CollectSprites(Node node, List<SpriteItem> destination)
    {
        if (!node.Visible) return;
        if (node.Components?.Sprite is { } settings && node.Runtime.Sprite is { } sprite && sprite.Refresh(ResolveSceneTexture))
            destination.Add(new(sprite, settings, node.WorldMatrix, node.LayerMask, sprite.LayerIndex(SortingLayers)));
        if (node.Runtime.SpriteRig is { } rig && rig.Refresh(this))
            destination.Add(new(null, rig.Look, node.WorldMatrix, node.LayerMask, rig.LayerIndex(SortingLayers), rig));
        foreach (var child in node.Children) CollectSprites(child, destination);
    }

    /// <summary>Game time the scene has run for, which animated tiles follow.</summary>
    internal double TileSeconds { get; set; }

    /// <summary>Appends the visible layers of the tilemaps in tree order.</summary>
    internal void CollectTilemaps(List<TilemapItem> destination) => CollectTilemaps(Root, destination);

    private void CollectTilemaps(Node node, List<TilemapItem> destination)
    {
        if (!node.Visible) return;
        if (node.Components?.Tilemap is { } settings && node.Runtime.Tilemap is { } map && map.Refresh(this))
            for (var index = 0; index < settings.Layers.Length; index++)
                if (settings.Layers[index] is { Visible: true, Tint.W: > 0 } layer)
                    destination.Add(new(map, map.LayerMeshes[index], layer, node.WorldMatrix, node.LayerMask, SortingLayers.IndexOf(layer.SortingLayer)));
        foreach (var child in node.Children) CollectTilemaps(child, destination);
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
            var assigned = node.Runtime.Decal?.Material;
            var material = assigned ?? new DecalMaterial(
                settings.AlbedoTexture is { } albedo ? ResolveSceneTexture?.Invoke(albedo, false) : null,
                settings.NormalTexture is { } normal ? ResolveSceneTexture?.Invoke(normal, true) : null);
            if (assigned is not null || settings.AlbedoTexture is null || material.Albedo is not null)
                destination.Add(new DecalInstance(node.WorldMatrix, material, settings));
        }
        if (node.Components?.Water is { WetShore: > 0 } && node.Runtime.Water?.WetShoreDecal() is { } wet)
            destination.Add(new DecalInstance(wet.Transform, default, wet.Settings));
        foreach (var child in node.Children) CollectNodeDecals(child, destination);
    }
}
