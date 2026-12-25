using System.Numerics;
using System.Text.Json.Serialization;
using Vultured.Animation;
using Vultured.Physics;
using Vultured.Splines;
using Vultured.Ui;

namespace Vultured;

/// <summary>Serializable components attached to a scene node.</summary>
public sealed record NodeComponents
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BakeStatic { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BakeOccluder { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MeshRendererSettings? MeshRenderer { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SpriteSettings? Sprite { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SpriteAnimatorSettings? SpriteAnimator { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SpriteRigSettings? SpriteRig { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TilemapSettings? Tilemap { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Light2DSettings? Light2D { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ShadowCaster2DSettings? ShadowCaster2D { get; init; }
    public NavAgentSettings? NavAgent { get; init; }
    public ParticleSettings? Particles { get; init; }
    public TrailSettings? Trail { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DecalSettings? Decal { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProjectorSettings? Projector { get; init; }
    public FlameSettings? Flame { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PostVolumeSettings? PostVolume { get; init; }
    /// <summary>A place with a weather of its own. App.GetWeatherRegion reads and changes it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherRegionSettings? WeatherRegion { get; init; }
    /// <summary>A picture of the surroundings that surfaces in a box or sphere reflect in place of the sky. App.GetReflectionProbe changes it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ReflectionProbeSettings? ReflectionProbe { get; init; }
    public AudioSourceSettings? Audio { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AcousticZoneSettings? AcousticZone { get; init; }
    public VideoSettings? Video { get; init; }
    public BodySettings? Body { get; init; }
    /// <summary>More shapes of this node's body, or of the nearest one above it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CollidersSettings? Colliders { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RigidBody2DSettings? RigidBody2D { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Joint2DSettings? Joint2D { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Character2DSettings? Character2D { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ForceZoneSettings? ForceZone { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WindZoneSettings? WindZone { get; init; }
    public SurfaceSettings? Surface { get; init; }
    public AnimatorSettings? Animator { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SpringBonesSettings? SpringBones { get; init; }
    /// <summary>Weights and expressions for the morph targets of the meshes on this node and below. App.GetMorphTargets plays them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MorphTargetsSettings? MorphTargets { get; init; }
    /// <summary>Shapes on the bones of a character that shots and blows are tested against. App.Hitboxes asks them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HitboxesSettings? Hitboxes { get; init; }
    /// <summary>Breaks into pieces when something hits it hard enough. App.GetBreakable hits, breaks and repairs it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BreakableSettings? Breakable { get; init; }
    /// <summary>Lets the character of the Animator on this node fall and flinch. App.GetCharacterRagdoll drives it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RagdollSettings? CharacterRagdoll { get; init; }
    public JointSettings? Joint { get; init; }
    public CharacterSettings? Character { get; init; }
    public PathSettings? Path { get; init; }
    public PathFollowerSettings? Follower { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ElectricArcSettings? ElectricArc { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CableSettings? Cable { get; init; }
    public TweenSettings? Tween { get; init; }
    public UiWidgetSettings? Widget { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldCanvasSettings? WorldCanvas { get; init; }
    public SurfacePaintSettings? Paint { get; init; }
    public HumanoidRagdollSettings? Ragdoll { get; init; }
    public MirrorPlane? Mirror { get; init; }
    public VehicleSettings? Vehicle { get; init; }
    public CameraSettings? Camera { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VirtualCameraSettings? VirtualCamera { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CameraShakeSourceSettings? CameraShakeSource { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PhotoModeSettings? PhotoMode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DialogueSettings? Dialogue { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SubtitlesSettings? Subtitles { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CutsceneSettings? Cutscene { get; init; }
    /// <summary>Runs a state machine on the node. App.GetStateMachine drives it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Logic.StateMachineSettings? StateMachine { get; init; }
    /// <summary>Runs a behaviour tree on the node. App.GetBehaviourTree drives it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Logic.BehaviourTreeSettings? BehaviourTree { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Camera2DSettings? Camera2D { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PointLightSettings? PointLight { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SpotLightSettings? SpotLight { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AreaLightSettings? AreaLight { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DirectionalLightSettings? DirectionalLight { get; init; }
    public WorldTextSettings? WorldText { get; init; }
    public WaterSettings? Water { get; init; }
    public RippleSettings? Ripple { get; init; }
    public ClothSettings? Cloth { get; init; }
    public SoftBodySettings? SoftBody { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FluidSettings? Fluid { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DynamicLayersSettings? DynamicLayers { get; init; }
    /// <summary>Makes save games keep this node's state. See <see cref="SaveGames"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SaveableSettings? Saveable { get; init; }
}

/// <summary>Settings for a trail that follows a node in Play mode.</summary>
public sealed record TrailSettings
{
    public float MinDistance { get; init; } = 0.1f;
    public float MaxAge { get; init; } = 1;
    public int MaxPoints { get; init; } = 256;
    public float MaxLength { get; init; }
    public float Width { get; init; } = 0.2f;
    public Keyframe[] WidthKeys { get; init; } =
        [new(0, 1, Interpolation: KeyInterpolation.Linear), new(1, 0, Interpolation: KeyInterpolation.Linear)];
    public Vector4 StartColor { get; init; } = Vector4.One;
    public Vector4 EndColor { get; init; } = new(1, 1, 1, 0);
    public TrailOrientation Orientation { get; init; }
    public Vector3 Up { get; init; } = Vector3.UnitY;
    public float MetersPerV { get; init; }
    public int CornerSubdivisions { get; init; } = 2;
    public float CornerAngle { get; init; } = MathF.PI / 6;
    public ParticleBlend Blend { get; init; } = ParticleBlend.Alpha;
    public float SoftnessDistance { get; init; }
    public string? Texture { get; init; }
}

/// <summary>Local video playback authored on a mesh or image widget.</summary>
public sealed record VideoSettings
{
    public string? File { get; init; }
    public bool Loop { get; init; }
    public bool Autoplay { get; init; } = true;
    public float Volume { get; init; } = 1;
    /// <summary>The mixer bus the sound of the video plays on.</summary>
    public string Bus { get; init; } = AudioMixer.MasterBus;
}

public enum HumanoidStartMode { Animated, Ragdoll, Powered }

/// <summary>Settings for the procedural humanoid in Play mode.</summary>
public sealed record HumanoidRagdollSettings
{
    public bool Walk { get; init; }
    public HumanoidStartMode StartMode { get; init; }
    public Vector4 ArmorColor { get; init; } = new(.08f, .52f, .65f, 1);
    public float ImpactThreshold { get; init; } = 10;
    public float DriveStiffness { get; init; } = 75;
    public float DriveDamping { get; init; } = 8;
    public float MaxDriveTorque { get; init; } = 90;
}

public sealed record SurfacePaintSettings
{
    public int Resolution { get; init; } = 256;
    public string? Source { get; init; }
    public Vector4 Background { get; init; } = Vector4.One;
    public TextureStroke[]? Strokes { get; init; }
}

public sealed record TextureStroke(Vector2 From, Vector2 To, float Radius, float Hardness, float Opacity,
    Vector4 Color, PaintBlendMode Blend = PaintBlendMode.Normal, bool Continue = false);

public enum TweenTarget { Position, Scale, Rotation }

public sealed record TweenSettings
{
    public TweenTarget Target { get; init; }
    public Vector3 To { get; init; }
    public float Duration { get; init; } = 1;
    public float Delay { get; init; }
    public EaseType Ease { get; init; }
    public int Repeat { get; init; }
    public bool Yoyo { get; init; }
    public Keyframe[] Curve { get; init; } = [];
}

public enum WidgetKind { Panel, Stack, Grid, ScrollView, Label, Button, Checkbox, Toggle, Select, TextInput, Slider, Progress, Image, TouchStick, TouchButton, SettingsButton }

public sealed record UiWidgetSettings
{
    public WidgetKind Kind { get; init; } = WidgetKind.Label;
    public string? Text { get; init; }
    public string? Tooltip { get; init; }
    public Align Horizontal { get; init; } = Align.Start;
    public Align Vertical { get; init; } = Align.Start;
    public Vector4 Margin { get; init; } = new(12, 12, 0, 0);
    public float Width { get; init; }
    public float Height { get; init; }
    public float Grow { get; init; }
    public bool Enabled { get; init; } = true;
    public bool Background { get; init; } = true;
    public Orientation Orientation { get; init; }
    public int Columns { get; init; } = 2;
    public float Spacing { get; init; } = 6;
    public bool Checked { get; init; }
    public float Min { get; init; }
    public float Max { get; init; } = 1;
    public float Value { get; init; }
    public float Step { get; init; }
    public LabelStyle LabelStyle { get; init; }
    public bool Wrap { get; init; }
    public bool Primary { get; init; }
    public string? Placeholder { get; init; }
    public string[] Options { get; init; } = [];
    public int Selected { get; init; } = -1;
    public string? Image { get; init; }
    public Vector4 Tint { get; init; } = Vector4.One;
    public string? Skin { get; init; }
    public Vector4 SkinBorders { get; init; } = new(8);
    /// <summary>The name input actions know a touch stick or button by, as <c>Touch/Stick:Name</c> or <c>Touch/Button:Name</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Control { get; init; }
    /// <summary>Shows a touch stick or button only where there is a touch screen.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TouchOnly { get; init; }
    /// <summary>
    /// A key of the string tables (<see cref="Localization"/>) whose text takes the place of <see cref="Text"/> and follows
    /// the language of the game. The tooltip, the placeholder and the picture have one of their own.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextKey { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TooltipKey { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PlaceholderKey { get; init; }
    /// <summary>A key whose asset is the picture in each language.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImageKey { get; init; }

    internal bool HasKeys => TextKey is not null || TooltipKey is not null || PlaceholderKey is not null || ImageKey is not null;
}

public enum PathGeometry { None, Strip, Road, Tube, Deform }

public enum ElectricArcMode { Segment, Path }

public sealed record ElectricArcSettings
{
    public ElectricArcMode Mode { get; init; }
    public string? EndNode { get; init; }
    public Vector3 EndOffset { get; init; } = Vector3.UnitX;
    public Vector3 EndNodeOffset { get; init; }
    public string? PathNode { get; init; }
    public float PathStart { get; init; }
    public float PathEnd { get; init; } = 1;
    public Vector3 Color { get; init; } = new(0.30f, 0.60f, 1);
    public float Width { get; init; } = 0.027f;
    public float Intensity { get; init; } = 6;
    public float LightRange { get; init; } = 5;
    public float RefreshSeconds { get; init; } = 0.075f;
    public bool Sparks { get; init; }
    public uint LayerMask { get; init; } = 1;
    public int Seed { get; init; } = 83;
    public int BranchCount { get; init; }
    public float BranchProbability { get; init; } = 1;
    public float Jaggedness { get; init; } = 0.13f;
}

public sealed record PathSettings
{
    public SplineType Type { get; init; } = SplineType.CatmullRom;
    public bool Closed { get; init; }
    public bool AutoHandles { get; init; } = true;
    public SplinePoint[] Points { get; init; } = [new(new(-3, 0, 0)), new(new(0, 0, -1)), new(new(3, 0, 0))];
    public PathGeometry Geometry { get; init; }
    public float Width { get; init; } = 1;
    public float Spacing { get; init; } = 0.25f;
    public bool Adaptive { get; init; }
    public bool Caps { get; init; } = true;
    public float MetersPerV { get; init; } = 1;
    public string? Module { get; init; }
    public ModuleFit Fit { get; init; }
    public bool Collision { get; init; }
    /// <summary>Keeps the path upright but for the roll of its points, as a road over hills needs. Off, it banks with the curve as little as it can.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Level { get; init; }

    /// <exception cref="ArgumentException">A value is out of range, or there are too few points.</exception>
    public void Validate()
    {
        if (!Enum.IsDefined(Type) || !Enum.IsDefined(Geometry) || !Enum.IsDefined(Fit))
            throw new ArgumentException("Unknown spline type or geometry mode.");
        if (Points is not { Length: >= 2 and <= 256 } || (Closed && Points.Length < 3))
            throw new ArgumentException("A spline needs 2–256 points and at least three for a closed curve.");
        for (var index = 0; index < Points.Length; index++)
        {
            var point = Points[index];
            Vector(point.Position, "point position");
            Vector(point.HandleIn, "incoming handle");
            Vector(point.HandleOut, "outgoing handle");
            Range(point.Scale, "point scale", 0.001f, 1000);
            Range(point.Roll, "point roll", -1000, 1000);
            if (index > 0 && Vector3.DistanceSquared(Points[index - 1].Position, point.Position) < 1e-8f)
                throw new ArgumentException("Adjacent control points need distinct positions.");
        }
        if (Closed && Vector3.DistanceSquared(Points[^1].Position, Points[0].Position) < 1e-8f)
            throw new ArgumentException("A closed spline must have distinct first and last control points.");
        Range(Width, "width", 0.01f, 1000);
        Range(MetersPerV, "metersPerV", 0.01f, 1000);
        Range(Spacing, "spacing", 0.01f, 10000);
        if (Collision && Geometry == PathGeometry.None) throw new ArgumentException("Spline collision requires generated mesh geometry.");

        static void Vector(Vector3 value, string name)
        {
            Range(value.X, name, -100000, 100000);
            Range(value.Y, name, -100000, 100000);
            Range(value.Z, name, -100000, 100000);
        }

        static void Range(float value, string name, float min, float max)
        {
            if (!(value >= min && value <= max)) throw new ArgumentException($"{name} must be between {min} and {max}.");
        }
    }
}

public sealed record PathFollowerSettings
{
    public string? PathNode { get; init; }
    public float Speed { get; init; } = 1;
    public FollowMode Mode { get; init; } = FollowMode.Loop;
    public bool Orient { get; init; } = true;
    public bool UseScale { get; init; }
    public bool DriveCamera { get; init; }
    public Vector3 Offset { get; init; }
    public float StartDistance { get; init; }
}

public enum JointKind { Fixed, Hinge, Slider, Ball, Distance, D6 }

public sealed record JointSettings
{
    public JointKind Kind { get; init; }
    public string? BodyA { get; init; }
    public string? BodyB { get; init; }
    public Vector3 Offset { get; init; }
    public Vector3 Axis { get; init; } = Vector3.UnitX;
    public bool CollideConnected { get; init; }
    public bool Breakable { get; init; }
    public float BreakForce { get; init; } = 1000;
    public float BreakTorque { get; init; } = 1000;
    public bool Limit { get; init; }
    public float Lower { get; init; }
    public float Upper { get; init; } = 1;
    public float SwingY { get; init; } = 0.8f;
    public float SwingZ { get; init; } = 0.8f;
    public float Spring { get; init; }
    public float Damping { get; init; }
    public bool Motor { get; init; }
    public float MotorSpeed { get; init; } = 1;
    public float MaxMotorForce { get; init; } = 1000;
    public JointMotion MotionX { get; init; }
    public JointMotion MotionY { get; init; }
    public JointMotion MotionZ { get; init; }
    public JointMotion Twist { get; init; }
    public JointMotion Swing1 { get; init; }
    public JointMotion Swing2 { get; init; }
    public D6Drive Drive { get; init; }
    public Vector3 DriveVelocity { get; init; }
    public Vector3 AngularDriveVelocity { get; init; }
}

public sealed record CharacterSettings
{
    public float Radius { get; init; } = 0.35f;
    public float Height { get; init; } = 1.8f;
    public float SlopeLimit { get; init; } = 45;
    public float StepOffset { get; init; } = 0.4f;
    public float JumpSpeed { get; init; } = 5;
    public bool Slide { get; init; } = true;
    public bool Keyboard { get; init; } = true;
    public float MoveSpeed { get; init; } = 4;
    public bool FollowCamera { get; init; }
    public Vector3 CameraOffset { get; init; } = new(0, 1.65f, 0);
}

public sealed record SurfaceSettings
{
    public SurfaceGraph? Graph { get; init; }
    /// <summary>
    /// A custom shader under <c>Assets/</c>, a <c>.shader.glsl</c> file, which draws the material in place of
    /// <see cref="Graph"/> and the engine's own surface. See docs/SHADERS.md.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Shader { get; init; }
    /// <summary>Values of the shader's parameters by name; the others keep the parent's, or the shader's default.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ShaderValues? ShaderParameters { get; init => field = value is { Count: > 0 } ? value : null; }
    /// <summary>What an instance's parents set in the shader's parameters. A material file does not store it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ShaderValues? InheritedShaderParameters { get; init => field = value is { Count: > 0 } ? value : null; }
    /// <summary>Every value set for the shader, here or in a parent.</summary>
    internal ShaderValues? AllShaderParameters => ShaderValues.Merge(ShaderParameters, InheritedShaderParameters);

    public Vector4 BaseColor { get; init; } = Vector4.One;
    /// <summary>
    /// The material asset this one is an instance of, under <c>Assets/</c>: every property outside <see cref="Overridden"/>
    /// follows it. Null for a material of its own, and ignored by a node's Surface material component.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? Parent { get; init; }
    /// <summary>The properties an instance sets for itself. A material file stores only those; reading one fills in the rest.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public MaterialProperties Overridden { get; init; }

    private bool Owns(MaterialProperties property) => (Overridden & property) != 0;

    /// <summary>This instance with every property it does not override taken from <paramref name="parent"/>.</summary>
    internal SurfaceSettings Over(SurfaceSettings parent) => this with
    {
        Graph = Owns(MaterialProperties.Graph) ? Graph : parent.Graph,
        Shader = Owns(MaterialProperties.Shader) ? Shader : parent.Shader,
        InheritedShaderParameters = Owns(MaterialProperties.Shader) ? null : parent.AllShaderParameters,
        BaseColor = Owns(MaterialProperties.BaseColor) ? BaseColor : parent.BaseColor,
        Metallic = Owns(MaterialProperties.Metallic) ? Metallic : parent.Metallic,
        Roughness = Owns(MaterialProperties.Roughness) ? Roughness : parent.Roughness,
        AlphaCutoff = Owns(MaterialProperties.AlphaCutoff) ? AlphaCutoff : parent.AlphaCutoff,
        AlphaMode = Owns(MaterialProperties.AlphaMode) ? AlphaMode : parent.AlphaMode,
        NormalStrength = Owns(MaterialProperties.NormalStrength) ? NormalStrength : parent.NormalStrength,
        OcclusionStrength = Owns(MaterialProperties.OcclusionStrength) ? OcclusionStrength : parent.OcclusionStrength,
        EmissiveColor = Owns(MaterialProperties.EmissiveColor) ? EmissiveColor : parent.EmissiveColor,
        Albedo = Owns(MaterialProperties.Albedo) ? Albedo : parent.Albedo,
        NormalMap = Owns(MaterialProperties.NormalMap) ? NormalMap : parent.NormalMap,
        MetallicRoughnessMap = Owns(MaterialProperties.MetallicRoughnessMap) ? MetallicRoughnessMap : parent.MetallicRoughnessMap,
        OcclusionMap = Owns(MaterialProperties.OcclusionMap) ? OcclusionMap : parent.OcclusionMap,
        EmissiveMap = Owns(MaterialProperties.EmissiveMap) ? EmissiveMap : parent.EmissiveMap,
        Projection = Owns(MaterialProperties.Projection) ? Projection : parent.Projection,
        TriplanarScale = Owns(MaterialProperties.TriplanarScale) ? TriplanarScale : parent.TriplanarScale,
        TriplanarSharpness = Owns(MaterialProperties.TriplanarSharpness) ? TriplanarSharpness : parent.TriplanarSharpness,
        UvTiling = Owns(MaterialProperties.UvTiling) ? UvTiling : parent.UvTiling,
        UvOffset = Owns(MaterialProperties.UvOffset) ? UvOffset : parent.UvOffset,
        UvRotation = Owns(MaterialProperties.UvRotation) ? UvRotation : parent.UvRotation,
        UvScroll = Owns(MaterialProperties.UvScroll) ? UvScroll : parent.UvScroll,
        SeparateNormalUv = Owns(MaterialProperties.SeparateNormalUv) ? SeparateNormalUv : parent.SeparateNormalUv,
        NormalUvTiling = Owns(MaterialProperties.NormalUvTiling) ? NormalUvTiling : parent.NormalUvTiling,
        NormalUvOffset = Owns(MaterialProperties.NormalUvOffset) ? NormalUvOffset : parent.NormalUvOffset,
        NormalUvRotation = Owns(MaterialProperties.NormalUvRotation) ? NormalUvRotation : parent.NormalUvRotation,
        NormalUvScroll = Owns(MaterialProperties.NormalUvScroll) ? NormalUvScroll : parent.NormalUvScroll,
        HeightMap = Owns(MaterialProperties.HeightMap) ? HeightMap : parent.HeightMap,
        DisplacementMode = Owns(MaterialProperties.DisplacementMode) ? DisplacementMode : parent.DisplacementMode,
        HeightScale = Owns(MaterialProperties.HeightScale) ? HeightScale : parent.HeightScale,
        HeightMidLevel = Owns(MaterialProperties.HeightMidLevel) ? HeightMidLevel : parent.HeightMidLevel,
        ParallaxDepthWrite = Owns(MaterialProperties.ParallaxDepthWrite) ? ParallaxDepthWrite : parent.ParallaxDepthWrite,
        MaxTessellationFactor = Owns(MaterialProperties.MaxTessellationFactor) ? MaxTessellationFactor : parent.MaxTessellationFactor,
        ClearCoatNormalMap = Owns(MaterialProperties.ClearCoatNormalMap) ? ClearCoatNormalMap : parent.ClearCoatNormalMap,
        Layers = Owns(MaterialProperties.Layers) ? Layers : parent.Layers,
        ShadingModel = Owns(MaterialProperties.ShadingModel) ? ShadingModel : parent.ShadingModel,
        ToonBands = Owns(MaterialProperties.ToonBands) ? ToonBands : parent.ToonBands,
        ToonRamp = Owns(MaterialProperties.ToonRamp) ? ToonRamp : parent.ToonRamp,
        ToonShadowThreshold = Owns(MaterialProperties.ToonShadowThreshold) ? ToonShadowThreshold : parent.ToonShadowThreshold,
        ToonSpecularStrength = Owns(MaterialProperties.ToonSpecularStrength) ? ToonSpecularStrength : parent.ToonSpecularStrength,
        ToonRimStrength = Owns(MaterialProperties.ToonRimStrength) ? ToonRimStrength : parent.ToonRimStrength,
        OutlineWidth = Owns(MaterialProperties.OutlineWidth) ? OutlineWidth : parent.OutlineWidth,
        OutlineColor = Owns(MaterialProperties.OutlineColor) ? OutlineColor : parent.OutlineColor,
        VertexColors = Owns(MaterialProperties.VertexColors) ? VertexColors : parent.VertexColors,
    };

    public float Metallic { get; init; }
    public float Roughness { get; init; } = 0.6f;
    public float AlphaCutoff { get; init; } = 0.5f;
    public AlphaMode AlphaMode { get; init; }
    public float NormalStrength { get; init; } = 1;
    public float OcclusionStrength { get; init; } = 1;
    public Vector3 EmissiveColor { get; init; }
    public string? Albedo { get; init; }
    public string? NormalMap { get; init; }
    public string? MetallicRoughnessMap { get; init; }
    public string? OcclusionMap { get; init; }
    public string? EmissiveMap { get; init; }
    public TextureProjection Projection { get; init; }
    public float TriplanarScale { get; init; } = TextureMapping.DefaultScale;
    public float TriplanarSharpness { get; init; } = TextureMapping.DefaultSharpness;
    public Vector2 UvTiling { get; init; } = Vector2.One;
    public Vector2 UvOffset { get; init; }
    public float UvRotation { get; init; }
    public Vector2 UvScroll { get; init; }
    /// <summary>The normal map takes the NormalUv fields instead of the Uv ones.</summary>
    public bool SeparateNormalUv { get; init; }
    public Vector2 NormalUvTiling { get; init; } = Vector2.One;
    public Vector2 NormalUvOffset { get; init; }
    public float NormalUvRotation { get; init; }
    public Vector2 NormalUvScroll { get; init; }
    internal UvTransform BaseUv => new() { Tiling = UvTiling, Offset = UvOffset, Rotation = UvRotation, Scroll = UvScroll };
    internal UvTransform? OwnNormalUv => !SeparateNormalUv ? null
        : new() { Tiling = NormalUvTiling, Offset = NormalUvOffset, Rotation = NormalUvRotation, Scroll = NormalUvScroll };
    /// <summary>The surface under a texture paint, whose strokes land at the mesh's own UVs. A separate normal map keeps its transform.</summary>
    internal SurfaceSettings AtMeshUvs() => this with
    {
        UvTiling = Vector2.One, UvOffset = default, UvRotation = 0, UvScroll = default, Projection = TextureProjection.Uv,
    };
    public string? HeightMap { get; init; }
    public DisplacementMode DisplacementMode { get; init; }
    public float HeightScale { get; init; } = DisplacementSettings.Default.HeightScale;
    public float HeightMidLevel { get; init; } = DisplacementSettings.Default.MidLevel;
    public bool ParallaxDepthWrite { get; init; }
    public int MaxTessellationFactor { get; init; } = DisplacementSettings.Default.MaxTessellationFactor;
    public string? ClearCoatNormalMap { get; init; }
    public MaterialLayers? Layers { get; init; }
    public ShadingModel ShadingModel { get; init; }
    public int ToonBands { get; init; } = 3;
    public string? ToonRamp { get; init; }
    public float ToonShadowThreshold { get; init; } = 0.5f;
    public float ToonSpecularStrength { get; init; } = 0.25f;
    public float ToonRimStrength { get; init; } = 0.3f;
    public float OutlineWidth { get; init; }
    public Vector3 OutlineColor { get; init; } = new(0.009f, 0.006f, 0.02f);
    /// <inheritdoc cref="Material.VertexColors"/>
    public bool VertexColors { get; init; } = true;
}

public sealed record ParticleSettings
{
    public int Capacity { get; init; } = 512;
    public int Seed { get; init; }
    public int Burst { get; init; }
    public float Rate { get; init; } = 50;
    public float LifetimeMin { get; init; } = 1;
    public float LifetimeMax { get; init; } = 2;
    public Vector3 Direction { get; init; } = Vector3.UnitY;
    public float ConeAngle { get; init; } = 0.3f;
    public EmitterShape Shape { get; init; } = EmitterShape.Cone;
    public float FanAngle { get; init; } = 0.5f;
    public float FanThickness { get; init; } = 0.02f;
    /// <summary>The fan's spread direction in the node's space, turned with the node as <see cref="Direction"/> is.</summary>
    public Vector3 FanAxis { get; init; } = Vector3.UnitX;
    public float SpeedMin { get; init; } = 1;
    public float SpeedMax { get; init; } = 2;
    public Vector3 Gravity { get; init; } = new(0, -9.81f, 0);
    public float Drag { get; init; }
    public float SpinMax { get; init; }
    public float StartSize { get; init; } = 0.1f;
    public float EndSize { get; init; } = 0.1f;
    public Vector4 StartColor { get; init; } = Vector4.One;
    public Vector4 EndColor { get; init; } = new(1, 1, 1, 0);
    public ParticleBlend Blend { get; init; } = ParticleBlend.Alpha;
    public float VelocityStretch { get; init; }
    public float MaxStretch { get; init; } = 1;
    public float SoftnessDistance { get; init; } = 0.1f;
    public string? Texture { get; init; }
    /// <inheritdoc cref="ParticleEmitter.WindInfluence"/>
    public float WindInfluence { get; init; } = 1;
    /// <inheritdoc cref="ParticleEmitter.GlobalWind"/>
    public bool GlobalWind { get; init; }
}

public sealed record FlameSettings
{
    public float Radius { get; init; } = 0.35f;
    public float Height { get; init; } = 1.6f;
    public float Intensity { get; init; } = 12;
    public float SoftnessDistance { get; init; } = 0.1f;
    public float Temperature { get; init; } = 2600;
    public float TurbulenceSpeed { get; init; } = 1;
    public float Seed { get; init; }
    public float LightIntensity { get; init; } = 8;
    public float LightRange { get; init; } = 7;
}

/// <summary>
/// The Audio source component: a sound that starts with the node and follows it. <c>App.GetAudioSource(node)</c> is its voice.
/// </summary>
public sealed record AudioSourceSettings
{
    /// <summary>A file under Assets: WAV, OGG, MP3, FLAC, Opus or M4A.</summary>
    public string? Clip { get; init; }
    /// <summary>The mixer bus the sound plays on.</summary>
    public string Bus { get; init; } = AudioMixer.SfxBus;
    /// <summary>
    /// Decodes the file while it plays instead of loading it whole, for music and long ambiences. A file that is not a WAV
    /// is always streamed.
    /// </summary>
    public bool Stream { get; init; }
    internal bool Streams => Stream || Clip?.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) == false;
    public bool Spatial { get; init; } = true;
    public bool Loop { get; init; }
    public float Gain { get; init; } = 1;
    public float Pitch { get; init; } = 1;
    public float ReferenceDistance { get; init; } = 1;
    public float MaxDistance { get; init; } = 50;
    public float Rolloff { get; init; } = 1;
    /// <summary>Cuts what lies above this frequency in Hz. 0 is off.</summary>
    public float LowPass { get; init; }
    /// <summary>Muffles a spatial sound while a physics body stands between it and the listener.</summary>
    public bool Occlusion { get; init; }
    /// <inheritdoc cref="AudioOcclusion.Volume"/>
    public float OcclusionVolume { get; init; } = 0.4f;
    /// <inheritdoc cref="AudioOcclusion.LowPass"/>
    public float OcclusionLowPass { get; init; } = 900;
    /// <inheritdoc cref="AudioOcclusion.LayerMask"/>
    public uint OcclusionLayers { get; init; } = uint.MaxValue;
}

public enum BodyMotion { Static, Dynamic, Kinematic }
public enum BodyShape
{
    Box,
    Sphere,
    Capsule,
    /// <summary>One hull around the mesh: a bowl is filled.</summary>
    ConvexMesh,
    /// <summary>The triangles themselves, for static bodies.</summary>
    TriangleMesh,
    /// <summary>Several hulls that follow a hollow or branching mesh, for bodies that move. See <see cref="ConvexDecompositionSettings"/>.</summary>
    ConvexPieces,
    /// <summary>No shape of the body's own: it is made of the Colliders components of its node and the nodes below.</summary>
    None,
}

/// <summary>How a moving body finds what it hits between two fixed steps.</summary>
public enum CollisionDetection
{
    /// <summary>Tests the pose at each step only: the cheapest, but a fast or small body can pass through a thin one.</summary>
    Discrete,
    /// <summary>Sweeps the body along its path and stops it at the first contact. Kinematic bodies fall back to Discrete.</summary>
    Continuous,
    /// <summary>
    /// Looks for contacts ahead along the current velocity. Cheaper than <see cref="Continuous"/> and works on kinematic
    /// bodies, but a body can react to a surface it would only have passed close to.
    /// </summary>
    Speculative,
}

/// <summary>World axes a body can be stopped from moving along or turning about.</summary>
[Flags]
public enum BodyAxes
{
    None = 0,
    PositionX = 1,
    PositionY = 2,
    PositionZ = 4,
    RotationX = 8,
    RotationY = 16,
    RotationZ = 32,
    Position = PositionX | PositionY | PositionZ,
    Rotation = RotationX | RotationY | RotationZ,
    All = Position | Rotation,
}

public sealed record BodySettings
{
    public BodyMotion Motion { get; init; }
    /// <summary>The body's own shape. <see cref="CollidersSettings"/> adds more.</summary>
    public BodyShape Shape { get; init; }
    /// <summary>How <see cref="BodyShape.ConvexPieces"/> splits the mesh; null uses the defaults.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ConvexDecompositionSettings? Decomposition { get; init; }
    public Vector3 BoxSize { get; init; } = Vector3.One;
    public float Radius { get; init; } = 0.5f;
    public float Height { get; init; } = 2;
    public Vector3 Offset { get; init; }
    public Quaternion OffsetRotation { get; init; } = Quaternion.Identity;
    /// <summary>Kilograms, spread over the volume of the shapes. <see cref="Density"/> replaces it.</summary>
    public float Mass { get; init; } = 1;
    /// <summary>Kilograms per cubic metre: the mass then follows from the shapes, now and whenever they change. 0 uses <see cref="Mass"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float Density { get; init; }
    public bool IsTrigger { get; init; }
    public int Layer { get; init; }
    public float StaticFriction { get; init; } = 0.6f;
    public float DynamicFriction { get; init; } = 0.5f;
    public float Restitution { get; init; } = 0.1f;
    /// <summary>What the body is made of: the asset key of a <see cref="SurfaceType"/>, or a name a script registered.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Surface { get; init; }
    public float LinearDamping { get; init; }
    public float AngularDamping { get; init; } = 0.05f;
    public CollisionDetection CollisionDetection { get; init; }

    /// <summary>World axes the simulation neither moves the body along nor turns it about.</summary>
    public BodyAxes LockedAxes { get; init; }

    /// <summary>Share of the world's gravity the body feels: 0 turns it off, a negative value pulls the other way.</summary>
    public float GravityScale { get; init; } = 1;

    /// <summary>Speed limit in m/s; 0 means no limit.</summary>
    public float MaxLinearVelocity { get; init; }

    /// <summary>Spin limit in rad/s; 0 means no limit.</summary>
    public float MaxAngularVelocity { get; init; } = 100;

    /// <summary>Starts at rest and stays there until something touches the body or a script wakes it.</summary>
    public bool StartAsleep { get; init; }

    /// <summary>Kinetic energy per kilogram (m²/s²) under which a body may fall asleep; 0 keeps it awake.</summary>
    public float SleepThreshold { get; init; } = 0.005f;

    /// <summary>Solver passes per step, 1 to 255. A joint raises them to at least 16 and 4 on the bodies it connects.</summary>
    public int SolverPositionIterations { get; init; } = 4;
    public int SolverVelocityIterations { get; init; } = 1;

    /// <summary>Centre of mass from the node's origin, scaled with the node like <see cref="Offset"/>; null uses the shape's centroid.</summary>
    public Vector3? CenterOfMassOffset { get; init; }

    /// <summary>Moments of inertia in kg·m² about the body's axes; null derives them from the shape and mass.</summary>
    public Vector3? InertiaTensor { get; init; }

    /// <summary>Density in kg/m³ that decides how deep the body floats in Water; 0 uses its mass over the volume of its shape. See <see cref="PhysicsBody.BuoyancyDensity"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float BuoyancyDensity { get; init; }
}
