using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Logic;
using Vultured.Physics;

namespace Vultured.Editor;

internal sealed record ComponentField(string Name, Type Type)
{
    /// <summary>The values of a custom shader, in a surface and in the overrides of a Mesh Renderer.</summary>
    public const string ShaderParameters = "shaderParameters";

    public static readonly ComponentField[] MaterialLayerFields = typeof(MaterialLayers).GetProperties()
        .Select(property => new ComponentField(JsonNamingPolicy.CamelCase.ConvertName(property.Name), property.PropertyType)).ToArray();

    public static readonly ComponentField[] MaterialOverrideFields = typeof(MaterialOverrides).GetProperties()
        .Where(property => !property.IsDefined(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute)))
        .Select(property => new ComponentField(JsonNamingPolicy.CamelCase.ConvertName(property.Name), property.PropertyType)).ToArray();

    /// <summary>What a field made of settings of its own holds while it is null; null for the other fields.</summary>
    public object? Members => Type == typeof(MaterialLayers) ? MaterialLayers.Default : Type == typeof(MaterialOverrides) ? new MaterialOverrides()
        : Type == typeof(UnderwaterSettings) ? new UnderwaterSettings() : null;

    /// <summary>Colors are edited with a picker.</summary>
    public bool IsColor => Name.EndsWith("Color", StringComparison.Ordinal) || Name is "color" or "tint" or "background" or "emission";

    /// <summary>
    /// Whether an edit on several nodes writes only the members the user changed, so dragging X leaves each node its own Y.
    /// A color or a rotation only makes sense whole.
    /// </summary>
    public bool PerMember => Members is not null
        || !IsColor && (Type == typeof(Vector2) || Type == typeof(Vector2?) || Type == typeof(Vector3) || Type == typeof(Vector3?)
            || Type == typeof(Vector4) || Type == typeof(Vector4?));

    /// <summary>Whether the value is a list or a row of locks, whose editor cannot show several values at once.</summary>
    public bool IsList => Type.IsArray || Type == typeof(BodyAxes);

    /// <summary>The type without the nullable wrapper of an optional setting.</summary>
    public Type Value => Nullable.GetUnderlyingType(Type) ?? Type;

    public object Describe() => new
    {
        name = Name,
        type = Type == typeof(Vector3) || Type == typeof(Vector3?) ? "vector3"
            : Type == typeof(Vector2) || Type == typeof(Vector2?) ? "vector2"
            : Type == typeof(Vector4) || Type == typeof(Vector4?) || Type == typeof(Quaternion) ? "vector4"
            : Type == typeof(Vultured.Splines.SplinePoint[]) ? "splinePoints"
            : Type == typeof(Vultured.Animation.Keyframe[]) ? "keyframes"
            : Type == typeof(string[]) ? "strings"
            : Type == typeof(Vector2[]) ? "points"
            : Type == typeof(TextureStroke[]) ? "textureStrokes"
            : Type == typeof(DynamicLayer[]) ? "dynamicLayers"
            : Type == typeof(TilemapLayer[]) ? "tilemapLayers"
            : Type == typeof(Collider2DSettings[]) ? "colliders2D"
            : Type == typeof(ColliderSettings[]) ? "colliders"
            : Type == typeof(AnimatorParameter[]) ? "animatorParameters"
            : Type == typeof(BlendSpaceSettings[]) ? "blendSpaces"
            : Type == typeof(AnimatorLayerSettings[]) ? "animatorLayers"
            : Type == typeof(AnimatorConstraintSettings[]) ? "animatorConstraints"
            : Type == typeof(SpringChainSettings[]) ? "springChains"
            : Type == typeof(SpringColliderSettings[]) ? "springColliders"
            : Type == typeof(CutsceneStep[]) ? "cutsceneSteps"
            : Type == typeof(MorphWeight[]) ? "morphWeights"
            : Type == typeof(MorphExpression[]) ? "morphExpressions"
            : Type == typeof(SpriteClip[]) ? "spriteClips"
            : Type == typeof(ShaderValues) ? "shaderParameters"
            : Value.IsDefined(typeof(FlagsAttribute)) ? "flags"
            : Value.IsEnum ? "enum"
            : Value == typeof(bool) ? "boolean"
            : Value == typeof(int) || Value == typeof(uint) || Type == typeof(byte) || Type == typeof(short) ? "integer"
            : Value == typeof(float) ? "number" : Members is not null || Type == typeof(JsonObject) ? "object" : "string",
        values = Value.IsEnum ? Enum.GetNames(Value) : null,
    };
}

internal sealed class ComponentType
{
    private readonly Func<NodeComponents, object?> _get;
    private readonly Func<NodeComponents, object?, NodeComponents> _set;
    private readonly Action<Node, object, ProjectAssets> _validate;

    public ComponentType(string name, string label, Type type, Func<NodeComponents, object?> get,
        Func<NodeComponents, object?, NodeComponents> set, Action<Node, object, ProjectAssets> validate)
    {
        Name = name;
        Label = label;
        DataType = type;
        Fields = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            // Only a material asset has a parent, and the asset inspector shows it.
            .Where(property => property.Name is not (nameof(SurfaceSettings.Parent) or nameof(SurfaceSettings.Overridden) or nameof(SurfaceSettings.InheritedShaderParameters))
                || type != typeof(SurfaceSettings))
            .Select(property => new ComponentField(JsonNamingPolicy.CamelCase.ConvertName(property.Name), property.PropertyType)).ToArray();
        _get = get;
        _set = set;
        _validate = validate;
    }

    public string Name { get; }
    public string Label { get; }
    public Type DataType { get; }
    public ComponentField[] Fields { get; }

    /// <summary>The property of <see cref="NodeComponents"/> that holds this component in a scene file.</summary>
    public string Section => field ??= JsonNamingPolicy.CamelCase.ConvertName(
        typeof(NodeComponents).GetProperties().Single(property => property.PropertyType == DataType).Name);

    public object Default => Activator.CreateInstance(DataType)!;
    public object? Get(Node node) => node.Components is { } config ? _get(config) : null;

    public object Set(Node node, JsonObject patch, ProjectAssets assets)
    {
        var settings = Validated(node, patch, assets);
        Assign(node, settings);
        return settings;
    }

    /// <summary>The node's settings with <paramref name="patch"/> merged in and validated; the node is not changed.</summary>
    public object Validated(Node node, JsonObject patch, ProjectAssets assets)
    {
        var merged = Serialize(Get(node) ?? Default);
        foreach (var (key, value) in patch)
        {
            var field = Array.Find(Fields, field => field.Name == key)
                ?? throw new ArgumentException($"Unknown {Name} setting '{key}'.");
            if (field.Members is { } members && value is JsonObject && merged[key] is null)
                merged[key] = JsonSerializer.SerializeToNode(members, field.Type, Workspace.Json);
            if (value is JsonObject fields && merged[key] is JsonObject nested)
            {
                foreach (var (member, memberValue) in fields)
                {
                    // The shader says which names there are; component_set asks it.
                    if (field.Type != typeof(ShaderValues) && field.Type != typeof(JsonObject) && !nested.ContainsKey(member)) throw new ArgumentException($"Unknown {Name} setting '{key}.{member}'.");
                    if (member == ComponentField.ShaderParameters && nested[member] is JsonObject set && memberValue is JsonObject changed)
                        foreach (var (parameter, given) in changed) set[parameter] = given?.DeepClone();
                    else if (memberValue is null && field.Type == typeof(JsonObject)) nested.Remove(member);
                    else nested[member] = memberValue?.DeepClone();
                }
            }
            else merged[key] = value?.DeepClone();
        }
        var settings = merged.Deserialize(DataType, Workspace.Json)!;
        _validate(node, settings, assets);
        return settings;
    }

    public void Assign(Node node, object settings) => node.Components = _set(node.Components ?? new(), settings);

    public JsonObject Serialize(object settings) => JsonSerializer.SerializeToNode(settings, DataType, Workspace.Json)!.AsObject();

    /// <summary>The settings with the switches and numbers that a scene file leaves out at their default written out, for the inspector to show.</summary>
    public JsonObject Shown(object settings)
    {
        var values = Serialize(settings);
        foreach (var field in Fields)
            if (field.Type.IsValueType && Nullable.GetUnderlyingType(field.Type) is null && !values.ContainsKey(field.Name))
                values[field.Name] = JsonSerializer.SerializeToNode(Activator.CreateInstance(field.Type), field.Type, Workspace.Json);
        return values;
    }

    /// <summary>
    /// The settings with unset material layers and overrides written out, so their fields compare one by one with those of another node.
    /// </summary>
    public JsonObject Comparable(object settings)
    {
        var values = Serialize(settings);
        foreach (var field in Fields)
            if (field.Members is { } members) values[field.Name] ??= JsonSerializer.SerializeToNode(members, field.Type, Workspace.Json);
        return values;
    }

    public void Remove(Node node)
    {
        if (node.Components is not { } config) return;
        var updated = _set(config, null);
        node.Components = updated == new NodeComponents() ? null : updated;
    }

    public void Validate(Node node, ProjectAssets assets)
    {
        if (Get(node) is { } value) _validate(node, value, assets);
    }
}

internal static class ComponentEditing
{
    public static ComponentType[] Types { get; } =
    [
        new("meshRenderer", "Mesh renderer", typeof(MeshRendererSettings), config => config.MeshRenderer,
            (config, value) => config with
            {
                MeshRenderer = value is MeshRendererSettings { Overrides.IsEmpty: true } settings ? settings with { Overrides = null } : (MeshRendererSettings?)value,
            },
            (_, value, assets) => CheckMeshRenderer((MeshRendererSettings)value, assets)),
        new("sprite", "Sprite", typeof(SpriteSettings), config => config.Sprite,
            (config, value) => config with { Sprite = (SpriteSettings?)value },
            (_, value, assets) => SpriteEditing.Check((SpriteSettings)value, assets)),
        new("spriteAnimator", "Sprite animator", typeof(SpriteAnimatorSettings), config => config.SpriteAnimator,
            (config, value) => config with { SpriteAnimator = (SpriteAnimatorSettings?)value },
            (_, value, _) => ((SpriteAnimatorSettings)value).Validate()),
        new("spriteRig", "Sprite rig", typeof(SpriteRigSettings), config => config.SpriteRig,
            (config, value) => config with { SpriteRig = (SpriteRigSettings?)value },
            (_, value, assets) => RigEditing.Check((SpriteRigSettings)value, assets)),
        new("tilemap", "Tilemap", typeof(TilemapSettings), config => config.Tilemap,
            (config, value) => config with { Tilemap = (TilemapSettings?)value },
            (_, value, assets) => TilemapEditing.Check((TilemapSettings)value, assets)),
        new("particles", "Particle emitter", typeof(ParticleSettings), config => config.Particles,
            (config, value) => config with { Particles = (ParticleSettings?)value },
            (_, value, assets) => CheckParticles((ParticleSettings)value, assets)),
        new("trail", "Trail emitter", typeof(TrailSettings), config => config.Trail,
            (config, value) => config with { Trail = (TrailSettings?)value },
            (_, value, assets) => CheckTrail((TrailSettings)value, assets)),
        new("decal", "Decal projector", typeof(DecalSettings), config => config.Decal,
            (config, value) => config with { Decal = (DecalSettings?)value },
            (_, value, assets) => CheckDecal((DecalSettings)value, assets)),
        new("projector", "Projector light", typeof(ProjectorSettings), config => config.Projector,
            (config, value) => config with { Projector = (ProjectorSettings?)value },
            (_, value, assets) => CheckProjector((ProjectorSettings)value, assets)),
        new("camera", "Camera", typeof(CameraSettings), config => config.Camera,
            (config, value) => config with { Camera = (CameraSettings?)value },
            (node, value, _) => CheckCamera(node, (CameraSettings)value)),
        new("camera2D", "Camera 2D", typeof(Camera2DSettings), config => config.Camera2D,
            (config, value) => config with { Camera2D = (Camera2DSettings?)value },
            (_, value, _) => ((Camera2DSettings)value).Validate()),
        new("virtualCamera", "Virtual camera", typeof(VirtualCameraSettings), config => config.VirtualCamera,
            (config, value) => config with { VirtualCamera = (VirtualCameraSettings?)value },
            (node, value, _) => CameraEditing.Check(node, (VirtualCameraSettings)value)),
        new("cameraShakeSource", "Camera shake source", typeof(CameraShakeSourceSettings), config => config.CameraShakeSource,
            (config, value) => config with { CameraShakeSource = (CameraShakeSourceSettings?)value },
            (_, value, _) => ((CameraShakeSourceSettings)value).Validate()),
        new("directionalLight", "Directional light", typeof(DirectionalLightSettings), config => config.DirectionalLight,
            (config, value) => config with { DirectionalLight = (DirectionalLightSettings?)value },
            (_, value, _) => CheckLight(((DirectionalLightSettings)value).Color, ((DirectionalLightSettings)value).Intensity)),
        new("pointLight", "Point light", typeof(PointLightSettings), config => config.PointLight,
            (config, value) => config with { PointLight = (PointLightSettings?)value },
            (_, value, assets) => CheckPointLight((PointLightSettings)value, assets)),
        new("spotLight", "Spot light", typeof(SpotLightSettings), config => config.SpotLight,
            (config, value) => config with { SpotLight = (SpotLightSettings?)value },
            (_, value, assets) => CheckSpotLight((SpotLightSettings)value, assets)),
        new("areaLight", "Area light", typeof(AreaLightSettings), config => config.AreaLight,
            (config, value) => config with { AreaLight = (AreaLightSettings?)value },
            (_, value, assets) => CheckAreaLight((AreaLightSettings)value, assets)),
        new("light2D", "Light 2D", typeof(Light2DSettings), config => config.Light2D,
            (config, value) => config with { Light2D = (Light2DSettings?)value },
            (_, value, assets) => Light2DEditing.Check((Light2DSettings)value, assets)),
        new("shadowCaster2D", "Shadow caster 2D", typeof(ShadowCaster2DSettings), config => config.ShadowCaster2D,
            (config, value) => config with { ShadowCaster2D = (ShadowCaster2DSettings?)value },
            (_, value, _) => ((ShadowCaster2DSettings)value).Validate()),
        new("worldText", "3D text", typeof(WorldTextSettings), config => config.WorldText,
            (config, value) => config with { WorldText = (WorldTextSettings?)value },
            (_, value, _) => CheckWorldText((WorldTextSettings)value)),
        new("forceZone", "Force zone", typeof(ForceZoneSettings), config => config.ForceZone,
            (config, value) => config with { ForceZone = (ForceZoneSettings?)value },
            (_, value, _) => ((ForceZoneSettings)value).Validate()),
        new("cable", "Cable", typeof(CableSettings), config => config.Cable,
            // The tube is drawn through a Mesh Renderer.
            (config, value) => config with { Cable = (CableSettings?)value, MeshRenderer = value is null ? config.MeshRenderer : config.MeshRenderer ?? new() },
            (node, value, _) => CheckCable(node, (CableSettings)value)),
        new("worldCanvas", "World canvas", typeof(WorldCanvasSettings), config => config.WorldCanvas,
            (config, value) => config with { WorldCanvas = (WorldCanvasSettings?)value },
            (_, value, _) => ((WorldCanvasSettings)value).Validate()),
        new("windZone", "Wind zone", typeof(WindZoneSettings), config => config.WindZone,
            (config, value) => config with { WindZone = (WindZoneSettings?)value },
            (_, value, _) => ((WindZoneSettings)value).Validate()),
        new("postVolume", "Post volume", typeof(PostVolumeSettings), config => config.PostVolume,
            (config, value) => config with { PostVolume = (PostVolumeSettings?)value },
            (_, value, assets) => CheckPostVolume((PostVolumeSettings)value, assets)),
        new("weatherRegion", "Weather region", typeof(WeatherRegionSettings), config => config.WeatherRegion,
            (config, value) => config with { WeatherRegion = (WeatherRegionSettings?)value }, (_, value, assets) => CheckWeatherRegion((WeatherRegionSettings)value, assets)),
        new("reflectionProbe", "Reflection probe", typeof(ReflectionProbeSettings), config => config.ReflectionProbe,
            (config, value) => config with { ReflectionProbe = (ReflectionProbeSettings?)value }, (_, value, _) => ((ReflectionProbeSettings)value).Validate()),
        new("water", "Water", typeof(WaterSettings), config => config.Water,
            (config, value) => config with { Water = (WaterSettings?)value },
            (node, value, assets) => CheckWater(node, (WaterSettings)value, assets)),
        new("ripple", "Ripple emitter", typeof(RippleSettings), config => config.Ripple,
            (config, value) => config with { Ripple = (RippleSettings?)value },
            (node, value, _) => CheckRipple(node, (RippleSettings)value)),
        new("cloth", "Cloth", typeof(ClothSettings), config => config.Cloth,
            (config, value) => config with { Cloth = (ClothSettings?)value },
            (node, value, _) =>
            {
                CheckSurfaceConflict(node, node.Components is { Water.Shape: WaterShape.Mesh } or { SoftBody: not null });
                ((ClothSettings)value).Validate();
            }),
        new("softBody", "Soft body", typeof(SoftBodySettings), config => config.SoftBody,
            (config, value) => config with { SoftBody = (SoftBodySettings?)value },
            (node, value, _) =>
            {
                CheckSurfaceConflict(node, node.Components is { Water.Shape: WaterShape.Mesh } or { Cloth: not null });
                ((SoftBodySettings)value).Validate();
            }),
        new("fluid", "Fluid", typeof(FluidSettings), config => config.Fluid,
            (config, value) => config with { Fluid = (FluidSettings?)value },
            (node, value, _) => CheckFluid(node, (FluidSettings)value)),
        new("flame", "Volumetric flame", typeof(FlameSettings), config => config.Flame,
            (config, value) => config with { Flame = (FlameSettings?)value },
            (_, value, _) => CheckFlame((FlameSettings)value)),
        new("audio", "Audio source", typeof(AudioSourceSettings), config => config.Audio,
            (config, value) => config with { Audio = (AudioSourceSettings?)value },
            (_, value, assets) => CheckAudio((AudioSourceSettings)value, assets)),
        new("acousticZone", "Acoustic zone", typeof(AcousticZoneSettings), config => config.AcousticZone,
            (config, value) => config with { AcousticZone = (AcousticZoneSettings?)value },
            (_, value, _) => ((AcousticZoneSettings)value).Validate()),
        new("video", "Video player", typeof(VideoSettings), config => config.Video,
            (config, value) => config with { Video = (VideoSettings?)value },
            (_, value, assets) => CheckVideo((VideoSettings)value, assets)),
        new("body", "Physics body", typeof(BodySettings), config => config.Body,
            (config, value) => config with { Body = (BodySettings?)value },
            (node, value, _) => CheckBody(node, (BodySettings)value)),
        new("colliders", "Colliders", typeof(CollidersSettings), config => config.Colliders,
            (config, value) => config with { Colliders = (CollidersSettings?)value },
            (node, value, _) => CheckColliders(node, (CollidersSettings)value)),
        new("rigidBody2D", "Rigid body 2D", typeof(RigidBody2DSettings), config => config.RigidBody2D,
            (config, value) => config with { RigidBody2D = (RigidBody2DSettings?)value },
            (node, value, _) => Check2D(node, "rigidBody2D", ((RigidBody2DSettings)value).Problem)),
        new("joint2D", "Joint 2D", typeof(Joint2DSettings), config => config.Joint2D,
            (config, value) => config with { Joint2D = (Joint2DSettings?)value },
            (node, value, _) => Check2D(node, "joint2D", ((Joint2DSettings)value).Problem)),
        new("character2D", "Character 2D", typeof(Character2DSettings), config => config.Character2D,
            (config, value) => config with { Character2D = (Character2DSettings?)value },
            (node, value, _) => Check2D(node, "character2D", ((Character2DSettings)value).Problem)),
        new("material", "Surface material", typeof(SurfaceSettings), config => config.Surface,
            (config, value) => config with { Surface = (SurfaceSettings?)value },
            (node, value, assets) => CheckMaterial(node, (SurfaceSettings)value, assets)),
        new("mirror", "Planar mirror", typeof(MirrorPlane), config => config.Mirror,
            (config, value) => config with { Mirror = (MirrorPlane?)value },
            (_, value, _) => CheckMirror((MirrorPlane)value)),
        new("springBones", "Spring bones", typeof(SpringBonesSettings), config => config.SpringBones,
            (config, value) => config with { SpringBones = (SpringBonesSettings?)value },
            (_, value, _) => ((SpringBonesSettings)value).Validate()),
        new("morphTargets", "Morph targets", typeof(MorphTargetsSettings), config => config.MorphTargets,
            (config, value) => config with { MorphTargets = (MorphTargetsSettings?)value },
            (_, value, _) => ((MorphTargetsSettings)value).Validate()),
        new("hitboxes", "Hitboxes", typeof(HitboxesSettings), config => config.Hitboxes,
            (config, value) => config with { Hitboxes = (HitboxesSettings?)value },
            (_, value, _) => ((HitboxesSettings)value).Validate()),
        new("animator", "Animator", typeof(AnimatorSettings), config => config.Animator,
            (config, value) => config with { Animator = (AnimatorSettings?)value },
            (node, value, assets) => CheckAnimator(node, (AnimatorSettings)value, assets)),
        new("breakable", "Breakable", typeof(BreakableSettings), config => config.Breakable,
            (config, value) => config with { Breakable = (BreakableSettings?)value },
            (_, value, assets) => CheckBreakable((BreakableSettings)value, assets)),
        new("characterRagdoll", "Ragdoll", typeof(RagdollSettings), config => config.CharacterRagdoll,
            (config, value) => config with { CharacterRagdoll = (RagdollSettings?)value },
            (_, value, assets) => RagdollEditing.Check((RagdollSettings)value, assets)),
        new("joint", "Physics joint", typeof(JointSettings), config => config.Joint,
            (config, value) => config with { Joint = (JointSettings?)value },
            (node, value, _) => CheckJoint(node, (JointSettings)value)),
        new("character", "Character controller", typeof(CharacterSettings), config => config.Character,
            (config, value) => config with { Character = (CharacterSettings?)value },
            (node, value, _) => CheckCharacter(node, (CharacterSettings)value)),
        new("ragdoll", "Humanoid ragdoll", typeof(HumanoidRagdollSettings), config => config.Ragdoll,
            (config, value) => config with { Ragdoll = (HumanoidRagdollSettings?)value },
            (node, value, _) => CheckRagdoll(node, (HumanoidRagdollSettings)value)),
        new("vehicle", "Vehicle", typeof(VehicleSettings), config => config.Vehicle,
            (config, value) => config with { Vehicle = (VehicleSettings?)value },
            (node, value, _) => CheckVehicle(node, (VehicleSettings)value)),
        new("path", "Spline path", typeof(PathSettings), config => config.Path,
            (config, value) => config with
            {
                Path = (PathSettings?)value,
                // Generated geometry is drawn through a Mesh Renderer, so a path that generates one brings it along.
                MeshRenderer = value is PathSettings { Geometry: not PathGeometry.None } ? config.MeshRenderer ?? new() : config.MeshRenderer,
            },
            (_, value, assets) => PathEditing.Validate((PathSettings)value, assets)),
        new("electricArc", "Electric arc", typeof(ElectricArcSettings), config => config.ElectricArc,
            (config, value) => config with { ElectricArc = (ElectricArcSettings?)value },
            (_, value, _) =>
            {
                var arc = (ElectricArcSettings)value;
                if (arc.PathStart < 0 || arc.PathEnd > 1 || arc.PathStart > arc.PathEnd)
                    throw new ArgumentException("Use an ordered path range within 0–1.");
                if (arc.BranchCount is < 0 or > ElectricArcState.MaxBranches || arc.BranchProbability is < 0 or > 1)
                    throw new ArgumentException("Use 0–8 branches and a probability within 0–1.");
            }),
        new("follower", "Spline follower", typeof(PathFollowerSettings), config => config.Follower,
            (config, value) => config with { Follower = (PathFollowerSettings?)value },
            (node, value, _) => PathEditing.ValidateFollower(node, (PathFollowerSettings)value)),
        new("tween", "Transform tween", typeof(TweenSettings), config => config.Tween,
            (config, value) => config with { Tween = (TweenSettings?)value },
            (node, value, _) => CheckTween(node, (TweenSettings)value)),
        new("widget", "UI widget", typeof(UiWidgetSettings), config => config.Widget,
            (config, value) => config with { Widget = (UiWidgetSettings?)value },
            (_, value, assets) => CheckWidget((UiWidgetSettings)value, assets)),
        new("paint", "Paintable surface", typeof(SurfacePaintSettings), config => config.Paint,
            (config, value) => config with { Paint = (SurfacePaintSettings?)value },
            (node, value, assets) => CheckPaint(node, (SurfacePaintSettings)value, assets)),
        new("dynamicLayers", "Dynamic layers", typeof(DynamicLayersSettings), config => config.DynamicLayers,
            (config, value) => config with { DynamicLayers = (DynamicLayersSettings?)value },
            (node, value, assets) => CheckDynamicLayers(node, (DynamicLayersSettings)value, assets)),
        new("saveable", "Saveable", typeof(SaveableSettings), config => config.Saveable,
            (config, value) => config with { Saveable = (SaveableSettings?)value }, (_, _, _) => { }),
        new("photoMode", "Photo mode", typeof(PhotoModeSettings), config => config.PhotoMode,
            (config, value) => config with { PhotoMode = (PhotoModeSettings?)value },
            (node, value, assets) => CheckPhotoMode(node, (PhotoModeSettings)value, assets)),
        new("stateMachine", "State machine", typeof(StateMachineSettings), config => config.StateMachine,
            (config, value) => config with { StateMachine = (StateMachineSettings?)value },
            (_, value, assets) => LogicProblems.CheckGraph((StateMachineSettings)value, assets, tree: false)),
        new("behaviourTree", "Behaviour tree", typeof(BehaviourTreeSettings), config => config.BehaviourTree,
            (config, value) => config with { BehaviourTree = (BehaviourTreeSettings?)value },
            (_, value, assets) => LogicProblems.CheckGraph((BehaviourTreeSettings)value, assets, tree: true)),
        new("dialogue", "Dialogue", typeof(DialogueSettings), config => config.Dialogue,
            (config, value) => config with { Dialogue = (DialogueSettings?)value },
            (node, value, assets) => StoryEditing.Check(node, (DialogueSettings)value, assets)),
        new("subtitles", "Subtitles", typeof(SubtitlesSettings), config => config.Subtitles,
            (config, value) => config with { Subtitles = (SubtitlesSettings?)value },
            (_, value, assets) => StoryEditing.Check((SubtitlesSettings)value, assets)),
        new("cutscene", "Cutscene", typeof(CutsceneSettings), config => config.Cutscene,
            (config, value) => config with { Cutscene = (CutsceneSettings?)value },
            (_, value, assets) => StoryEditing.Check((CutsceneSettings)value, assets)),
        new("navAgent", "Nav agent", typeof(NavAgentSettings), config => config.NavAgent,
            (config, value) => config with { NavAgent = (NavAgentSettings?)value },
            (_, value, _) =>
            {
                var agent = (NavAgentSettings)value;
                Vector(agent.Destination, "destination");
                Range(agent.Speed, "speed", 0, 100);
                Range(agent.TurnSpeed, "turnSpeed", 0, 100);
            }),
    ];

    private static void CheckCamera(Node node, CameraSettings settings)
    {
        _ = settings.CreateView();
        if (settings.MonitorNode is { } id && !(FindReference(node, id) is { } monitor && HasMesh(monitor)))
            throw new ArgumentException("Choose a monitor node with a mesh.");
    }

    private static void CheckLight(Vector3 color, float intensity, float range = 1)
    {
        Color(new Vector4(color, 1), "color");
        Range(intensity, "intensity", 0);
        Range(range, "range", 0.01f);
    }

    private static void CheckShadow(PointShadowResolution resolution, float bias, float normalBias, float softness, float nearPlane)
    {
        if (!Enum.IsDefined(resolution)) throw new ArgumentException("Choose a shadow resolution.");
        Range(bias, "shadowBias", 0, 16);
        Range(normalBias, "shadowNormalBias", 0, 16);
        Range(softness, "shadowSoftness", 0, 10);
        Range(nearPlane, "shadowNearPlane", 0.001f);
    }

    private static void CheckPointLight(PointLightSettings settings, ProjectAssets assets)
    {
        CheckLight(settings.Color, settings.Intensity, settings.Range);
        CheckShadow(settings.ShadowResolution, settings.ShadowBias, settings.ShadowNormalBias, settings.ShadowSoftness, settings.ShadowNearPlane);
        Range(settings.FogScattering, "fogScattering", 0, 100);
        LightProfileEditing.Check(settings.Profile, assets);
        if (settings.Cookie is not { Length: > 0 } cookie) return;
        var faces = cookie.Split(';');
        if (faces.Length != CubeTexture.FaceCount) throw new ArgumentException("A point cookie requires six square image files in Assets.");
        foreach (var face in faces) assets.ValidateImage(face);
    }

    private static void CheckSpotLight(SpotLightSettings settings, ProjectAssets assets)
    {
        CheckLight(settings.Color, settings.Intensity, settings.Range);
        Range(settings.OuterAngle, "outerAngle", 0.001f, MathF.PI / 2 - 0.001f);
        Range(settings.InnerAngle, "innerAngle", 0, settings.OuterAngle);
        CheckShadow(settings.ShadowResolution, settings.ShadowBias, settings.ShadowNormalBias, settings.ShadowSoftness, settings.ShadowNearPlane);
        Range(settings.FogScattering, "fogScattering", 0, 100);
        LightProfileEditing.Check(settings.Profile, assets);
        if (settings.Cookie is { Length: > 0 } cookie) assets.ValidateImage(cookie);
    }

    private static void CheckAreaLight(AreaLightSettings settings, ProjectAssets assets)
    {
        CheckLight(settings.Color, settings.Intensity, settings.Range);
        Range(settings.Size.X, "size.x", 0.001f);
        Range(settings.Size.Y, "size.y", 0.001f);
        CheckShadow(settings.ShadowResolution, settings.ShadowBias, settings.ShadowNormalBias, settings.ShadowSoftness, settings.ShadowNearPlane);
        if (settings.Image is { Length: > 0 } image) assets.ValidateImage(image);
    }

    private static void CheckPhotoMode(Node node, PhotoModeSettings settings, ProjectAssets assets)
    {
        settings.Validate();
        if (settings.Logo is { Length: > 0 } logo) assets.ValidateImage(logo);
        // A subject that was deleted since must not stand in the way of the other settings.
        if (settings.SubjectNode is { } id && id != node.Components?.PhotoMode?.SubjectNode && FindReference(node, id) is null)
            throw new ArgumentException("Choose a node of this scene as the subject.");
    }

    private static void CheckPostVolume(PostVolumeSettings settings, ProjectAssets assets)
    {
        settings.Validate();
        if (settings.Lut is { Length: > 0 } lut) assets.ValidateColorTable(lut);
    }

    private static void CheckWeatherRegion(WeatherRegionSettings settings, ProjectAssets assets)
    {
        settings.Validate();
        WeatherEditing.CheckProfile(settings.Profile, assets);
    }

    private static void CheckRipple(Node node, RippleSettings settings)
    {
        settings.Validate();
        if (settings.WaterNode is { } id && FindReference(node, id)?.Components?.Water is null)
            throw new ArgumentException("Choose a node with Water, or none for the water under this node.");
    }

    internal static Node? FindReference(Node node, string id)
    {
        if (!Guid.TryParse(id, out var guid)) return null;
        while (node.Parent is { } parent) node = parent;
        return Scene.AuthoredNodes(node).FirstOrDefault(candidate => candidate.Id == guid);
    }

    private static void CheckSurfaceConflict(Node node, bool conflict)
    {
        if (conflict) throw new ArgumentException($"Node '{node.Name}' can have one mesh-shaped water, cloth or soft body surface.");
    }

    private static void CheckWater(Node node, WaterSettings settings, ProjectAssets assets)
    {
        settings.Validate();
        if (settings.Shape == WaterShape.Mesh) CheckSurfaceConflict(node, node.Components is { Cloth: not null } or { SoftBody: not null });
        if (settings.FlowMap is { } flow) assets.ValidateImage(flow);
        if (settings.NormalMap is { } normal) assets.ValidateImage(normal);
    }

    private static void CheckFluid(Node node, FluidSettings settings)
    {
        settings.Validate();
        var scale = Matrix4x4.Decompose(node.WorldMatrix, out var nodeScale, out _, out _) ? Vector3.Abs(nodeScale) : Vector3.One;
        var cells = settings.Size * scale / (2 * settings.ParticleRadius) + new Vector3(1e-3f);
        if (settings.Fill == FluidFill.Box && MathF.Floor(cells.X) * MathF.Floor(cells.Y) * MathF.Floor(cells.Z) > settings.MaxParticles)
            throw new ArgumentException("The Fill box holds more particles than Max particles: shrink Size, raise Particle radius or Max particles.");
    }

    private static void CheckWorldText(WorldTextSettings settings)
    {
        Range(settings.Size, "size", 0.001f);
        Range(settings.ScreenSize, "screenSize", 0);
        Range(settings.OutlineWidth, "outlineWidth", 0, 0.0625f);
        if (settings.Text is null || !Enum.IsDefined(settings.Alignment) || !Enum.IsDefined(settings.Orientation) ||
            !float.IsFinite(settings.Color.LengthSquared()) || !float.IsFinite(settings.OutlineColor.LengthSquared()) ||
            !float.IsFinite(settings.ShadowColor.LengthSquared()) || !float.IsFinite(settings.ShadowOffset.LengthSquared()))
            throw new ArgumentException("Choose valid text, alignment, orientation and colors.");
    }

    private static void CheckVideo(VideoSettings settings, ProjectAssets assets)
    {
        Range(settings.Volume, "volume", 0, 1);
        if (settings.File is { Length: > 0 } file && !File.Exists(assets.TextureFile(file)))
            throw new ArgumentException($"Video asset '{settings.File}' does not exist.");
    }

    private static void CheckRagdoll(Node node, HumanoidRagdollSettings settings)
    {
        RagdollMath.RequireRigid(node.WorldMatrix, nameof(node));
        if (!Enum.IsDefined(settings.StartMode) ||
            !float.IsFinite(settings.ArmorColor.LengthSquared()) ||
            !float.IsFinite(settings.ImpactThreshold) || settings.ImpactThreshold <= 0 ||
            !float.IsFinite(settings.DriveStiffness) || settings.DriveStiffness < 0 ||
            !float.IsFinite(settings.DriveDamping) || settings.DriveDamping < 0 ||
            !float.IsFinite(settings.MaxDriveTorque) || settings.MaxDriveTorque <= 0)
            throw new ArgumentException("Choose a start mode, a positive impact threshold and torque, and non-negative drive gains.");
    }

    private static void CheckVehicle(Node node, VehicleSettings settings)
    {
        RagdollMath.RequireRigid(node.WorldMatrix, nameof(node));
        if (node.Components?.Body is not null || node.Components?.Character is not null || node.Components?.Ragdoll is not null)
            throw new ArgumentException("A vehicle builds its own body: remove the physics body, character or ragdoll from this node.");
        if (!Enum.IsDefined(settings.Backend)) throw new ArgumentException("Unknown vehicle backend.");
        Color(settings.BodyColor, "bodyColor");
        // The description repeats every range check with the field's name.
        settings.ToDescription();
    }

    public static ComponentType Find(string name) => Types.FirstOrDefault(type => type.Name == name)
        ?? throw new ArgumentException($"Unknown component '{name}'. Use component_types to discover supported types.");

    public static void ValidateScene(Scene scene, ProjectAssets assets)
    {
        using var once = ProjectAssets.CheckFilesOnce();
        foreach (var node in SceneEditing.Traverse(scene.Root))
            foreach (var component in Types)
                component.Validate(node, assets);
    }

    private static void CheckProjector(ProjectorSettings settings, ProjectAssets assets)
    {
        if (!ProjectorProjection.ValidOptics(settings))
            throw new ArgumentException("Choose a 1–179 degree field of view, positive orthographic size, and ordered near and far planes.");
        Color(new Vector4(settings.Color, 1), "color");
        Range(settings.Intensity, "intensity", 0);
        Range(settings.EdgeSoftness, "edgeSoftness", 0, 0.5f);
        Range(settings.Vignette, "vignette", 0, 1);
        if (settings.Image is { Length: > 0 } image) assets.ValidateImage(image);
    }

    private static void CheckDecal(DecalSettings settings, ProjectAssets assets)
    {
        if (!DecalProjection.ValidSize(settings.Size)) throw new ArgumentException("All box dimensions must be positive and finite.");
        Color(settings.Tint, "tint");
        Range(settings.Blend, "blend", 0, 1);
        Range(settings.AlbedoWeight, "albedoWeight", 0, 1);
        Range(settings.NormalStrength, "normalStrength", 0);
        Range(settings.Roughness, "roughness", -1, 1);
        Range(settings.Metallic, "metallic", -1, 1);
        Range(settings.AngleStart, "angleStart", 0, 89.9f);
        Range(settings.AngleEnd, "angleEnd", settings.AngleStart + 0.05f, 90);
        Range(settings.FadeStart, "fadeStart", 0);
        Range(settings.FadeEnd, "fadeEnd", 0);
        if (settings.FadeEnd > 0) Range(settings.FadeEnd, "fadeEnd", settings.FadeStart + 0.001f);
        if (settings.AlbedoTexture is { } albedo) assets.ValidateImage(albedo);
        if (settings.NormalTexture is { } normal) assets.ValidateImage(normal);
    }

    private static void CheckTrail(TrailSettings settings, ProjectAssets assets)
    {
        Range(settings.MinDistance, "minDistance", 0);
        Range(settings.MaxAge, "maxAge", 0.001f);
        Range(settings.MaxPoints, "maxPoints", 1, 4096);
        Range(settings.MaxLength, "maxLength", 0);
        Range(settings.Width, "width", 0);
        Range(settings.MetersPerV, "metersPerV", 0);
        Range(settings.CornerSubdivisions, "cornerSubdivisions", 0, Vultured.Splines.TrailEmitter.MaxCornerSubdivisions);
        Range(settings.CornerAngle, "cornerAngle", 0, MathF.PI);
        Range(settings.SoftnessDistance, "softnessDistance", 0);
        Range(settings.Up.LengthSquared(), "up length squared", 1e-8f);
        Color(settings.StartColor, "startColor");
        Color(settings.EndColor, "endColor");
        if (!Enum.IsDefined(settings.Orientation) || !Enum.IsDefined(settings.Blend))
            throw new ArgumentException("Unknown trail orientation or blend.");
        if (settings.WidthKeys is null) throw new ArgumentException("widthKeys must be an array.");
        foreach (var key in settings.WidthKeys)
        {
            Range(key.Time, "width key age", 0, 1);
            Range(key.Value, "width key value", 0);
            if (!float.IsFinite(key.InTangent) || !float.IsFinite(key.OutTangent) ||
                !Enum.IsDefined(key.Interpolation) || !Enum.IsDefined(key.Tangents))
                throw new ArgumentException("Choose finite tangents and a supported width key interpolation.");
        }
        if (settings.Texture is { } texture) assets.ValidateImage(texture);
    }

    private static void CheckParticles(ParticleSettings settings, ProjectAssets assets)
    {
        Range(settings.Capacity, "capacity", 1, 100000);
        Range(settings.Burst, "burst", 0, settings.Capacity);
        Range(settings.Rate, "rate", 0, 100000);
        Range(settings.LifetimeMin, "lifetimeMin", 0.001f);
        Range(settings.LifetimeMax, "lifetimeMax", settings.LifetimeMin);
        Vector(settings.Direction, "direction");
        if (settings.Direction.LengthSquared() < 1e-8f || !float.IsFinite(settings.Direction.LengthSquared()))
            throw new ArgumentException("direction must have a nonzero, finite length.");
        Range(settings.ConeAngle, "coneAngle", 0, MathF.PI);
        if (!Enum.IsDefined(settings.Shape)) throw new ArgumentException("Unknown emitter shape.");
        Range(settings.FanAngle, "fanAngle", 0, MathF.PI);
        Range(settings.FanThickness, "fanThickness", 0, MathF.PI / 2);
        Vector(settings.FanAxis, "fanAxis");
        Range(settings.SpeedMin, "speedMin", 0);
        Range(settings.SpeedMax, "speedMax", settings.SpeedMin);
        Vector(settings.Gravity, "gravity");
        Range(settings.Drag, "drag", 0);
        Range(settings.SpinMax, "spinMax", 0);
        Range(settings.StartSize, "startSize", 0);
        Range(settings.EndSize, "endSize", 0);
        Color(settings.StartColor, "startColor");
        Color(settings.EndColor, "endColor");
        Range(settings.VelocityStretch, "velocityStretch", 0);
        Range(settings.MaxStretch, "maxStretch", 0);
        Range(settings.SoftnessDistance, "softnessDistance", 0);
        if (!Enum.IsDefined(settings.Blend)) throw new ArgumentException("Unknown particle blend.");
        if (settings.Texture is { } texture) assets.ValidateImage(texture);
    }

    private static void CheckFlame(FlameSettings settings)
    {
        Range(settings.Radius, "radius", 0.001f);
        Range(settings.Height, "height", 0.001f);
        Range(settings.Intensity, "intensity", 0);
        Range(settings.SoftnessDistance, "softnessDistance", 0);
        Range(settings.Temperature, "temperature", 1000, 12000);
        Range(settings.TurbulenceSpeed, "turbulenceSpeed", 0);
        Range(settings.Seed, "seed", -float.MaxValue);
        Range(settings.LightIntensity, "lightIntensity", 0);
        Range(settings.LightRange, "lightRange", 0.001f);
    }

    private static void CheckAudio(AudioSourceSettings settings, ProjectAssets assets)
    {
        Range(settings.Gain, "gain", 0);
        Range(settings.Pitch, "pitch", 0.01f);
        Range(settings.ReferenceDistance, "referenceDistance", 0.001f);
        Range(settings.MaxDistance, "maxDistance", settings.ReferenceDistance);
        Range(settings.Rolloff, "rolloff", 0);
        ArgumentNullException.ThrowIfNull(settings.Bus);
        CheckCutoff(settings.LowPass, "lowPass");
        CheckCutoff(settings.OcclusionLowPass, "occlusionLowPass");
        Range(settings.OcclusionVolume, "occlusionVolume", 0, 1);
        if (settings.Clip is not { } key) return;
        if (settings.Streams)
        {
            if (!ProjectAssets.IsAudio(key)) throw new ArgumentException($"'{key}' is not a sound file. Use WAV, OGG, MP3, FLAC, Opus or M4A.");
            if (!File.Exists(assets.TextureFile(key))) throw new FileNotFoundException($"The sound '{key}' was not found.");
        }
        else if (assets.ReadAudio(key).Channels != 1 && settings.Spatial)
            throw new ArgumentException("Spatial audio requires a mono WAV. Turn on Stream to mix this one down.");
    }

    private static void CheckCutoff(float value, string name)
    {
        if (value != 0) Range(value, name, AudioBusSettings.MinCutoff, AudioBusSettings.MaxCutoff);
    }

    /// <summary>What on the node also moves it, so that it cannot have the 2D component <paramref name="type"/>.</summary>
    private static string? Conflict2D(NodeComponents components, string type) => components switch
    {
        { Body: not null } or { Character: not null } or { Vehicle: not null } or { Ragdoll: not null } when type != "joint2D" =>
            "A 3D body moves this node; use another node.",
        { Character2D: not null } when type == "rigidBody2D" => "Character 2D has its own collider.",
        { RigidBody2D: not null } when type == "character2D" => "Rigid body 2D is on this node; use another node.",
        _ => null,
    };

    private static void Check2D(Node node, string type, string? problem)
    {
        if ((node.Components is { } components ? Conflict2D(components, type) : null) is { } conflict) throw new ArgumentException(conflict);
        if (problem is not null) throw new ArgumentException(problem);
    }

    /// <summary>The unit of a Joint 2D setting, which depends on what the joint does.</summary>
    internal static string Joint2DUnit(string name, string kind) => (name, kind) switch
    {
        ("lower" or "upper", nameof(Joint2DKind.Hinge)) => "°",
        ("lower" or "upper", _) => "m",
        ("motorSpeed", nameof(Joint2DKind.Slider)) => "m/s",
        ("motorSpeed", _) => "°/s",
        (_, nameof(Joint2DKind.Slider)) => "N",
        _ => "N·m",
    };

    private static void CheckBody(Node node, BodySettings settings)
    {
        if (node.Components?.Character is not null) throw new ArgumentException("Put the body and character controller on different nodes.");
        if (!Enum.IsDefined(settings.Motion) || !Enum.IsDefined(settings.Shape))
            throw new ArgumentException("Unknown physics motion or shape.");
        Range(settings.Layer, "layer", 0, 31);
        Range(settings.Mass, "mass", 0.001f);
        Range(settings.Radius, "radius", 0.001f);
        Range(settings.Height, "height", settings.Shape == BodyShape.Capsule ? settings.Radius * 2 : 0.001f);
        Range(settings.BoxSize.X, "boxSize.x", 0.001f);
        Range(settings.BoxSize.Y, "boxSize.y", 0.001f);
        Range(settings.BoxSize.Z, "boxSize.z", 0.001f);
        Vector(settings.Offset, "offset");
        Range(settings.OffsetRotation.LengthSquared(), "offset rotation length squared", 0.000001f);
        Range(settings.StaticFriction, "staticFriction", 0);
        Range(settings.DynamicFriction, "dynamicFriction", 0);
        Range(settings.Restitution, "restitution", 0, 1);
        Range(settings.LinearDamping, "linearDamping", 0);
        Range(settings.AngularDamping, "angularDamping", 0);
        if (!Enum.IsDefined(settings.CollisionDetection)) throw new ArgumentException("Unknown collision detection.");
        if ((settings.LockedAxes & ~BodyAxes.All) != 0) throw new ArgumentException("Unknown locked axis.");
        Range(settings.GravityScale, "gravityScale", -float.MaxValue);
        Range(settings.MaxLinearVelocity, "maxLinearVelocity", 0);
        Range(settings.MaxAngularVelocity, "maxAngularVelocity", 0);
        Range(settings.SleepThreshold, "sleepThreshold", 0);
        Range(settings.BuoyancyDensity, "buoyancyDensity", 0);
        Range(settings.SolverPositionIterations, "solverPositionIterations", 1, 255);
        Range(settings.SolverVelocityIterations, "solverVelocityIterations", 1, 255);
        if (settings.CenterOfMassOffset is { } center) Vector(center, "centerOfMassOffset");
        if (settings.InertiaTensor is { } inertia)
        {
            Range(inertia.X, "inertiaTensor.x", 0.000001f);
            Range(inertia.Y, "inertiaTensor.y", 0.000001f);
            Range(inertia.Z, "inertiaTensor.z", 0.000001f);
        }
        Range(settings.Density, "density", 0);
        if (settings.Decomposition?.Problem is { } problem) throw new ArgumentException(problem);
        if (settings.Shape is BodyShape.ConvexMesh or BodyShape.TriangleMesh or BodyShape.ConvexPieces && !HasMesh(node))
            throw new ArgumentException("A mesh collider requires a node with a mesh.");
        if (settings.Shape == BodyShape.TriangleMesh && (settings.Motion != BodyMotion.Static || settings.IsTrigger))
            throw new ArgumentException("A triangle mesh collider requires a static non-trigger body.");
    }

    private static void CheckColliders(Node node, CollidersSettings settings)
    {
        if (settings.Problem is { } problem) throw new ArgumentException(problem);
        if (settings.Shapes.Any(shape => shape.Shape is BodyShape.ConvexMesh or BodyShape.TriangleMesh or BodyShape.ConvexPieces) && !HasMesh(node))
            throw new ArgumentException("A mesh collider requires a node with a mesh.");
        if (settings.Shapes.Any(shape => shape.Shape == BodyShape.TriangleMesh) && CompoundShapes.BodyOf(node)?.Components?.Body is { Motion: not BodyMotion.Static })
            throw new ArgumentException("A triangle mesh collider requires a static body.");
    }

    private static void CheckJoint(Node node, JointSettings value)
    {
        if (!Enum.IsDefined(value.Kind) || !Enum.IsDefined(value.Drive) || !Enum.IsDefined(value.MotionX)
            || !Enum.IsDefined(value.MotionY) || !Enum.IsDefined(value.MotionZ) || !Enum.IsDefined(value.Twist)
            || !Enum.IsDefined(value.Swing1) || !Enum.IsDefined(value.Swing2))
            throw new ArgumentException("Unknown joint kind, drive or motion.");
        _ = PhysicsAuthoring.JointBodies(node, value);
        Vector(value.Offset, "offset");
        Vector(value.Axis, "axis");
        Range(value.Axis.LengthSquared(), "axis length squared", 0.00000001f);
        Range(value.BreakForce, "breakForce", 0);
        Range(value.BreakTorque, "breakTorque", 0);
        Range(value.Spring, "spring", 0);
        Range(value.Damping, "damping", 0);
        Range(value.MotorSpeed, "motorSpeed", -float.MaxValue);
        Range(value.MaxMotorForce, "maxMotorForce", 0);
        Vector(value.DriveVelocity, "driveVelocity");
        Vector(value.AngularDriveVelocity, "angularDriveVelocity");
        if (value is { Kind: JointKind.Distance })
        {
            Range(value.Lower, "lower", 0);
            if (value.Limit) Range(value.Upper, "upper", value.Lower);
        }
        else if (value.Limit)
        {
            Range(value.Lower, "lower", value.Kind == JointKind.Hinge ? -3.13f : -float.MaxValue);
            Range(value.Upper, "upper", value.Lower + 0.0001f, value.Kind == JointKind.Hinge ? 3.13f : float.MaxValue);
        }
        if (value.Kind is JointKind.Ball or JointKind.D6)
        {
            Range(value.SwingY, "swingY", 0.001f, 3.13f);
            Range(value.SwingZ, "swingZ", 0.001f, 3.13f);
        }
    }

    private static void CheckCharacter(Node node, CharacterSettings value)
    {
        if (node.Components?.Body is not null) throw new ArgumentException("Put the body and character controller on different nodes.");
        Range(value.Radius, "radius", 0.001f);
        Range(value.Height, "height", value.Radius * 2 + 0.001f);
        Range(value.SlopeLimit, "slopeLimit", 0, 90);
        Range(value.StepOffset, "stepOffset", 0, value.Height);
        Range(value.JumpSpeed, "jumpSpeed", 0);
        Range(value.MoveSpeed, "moveSpeed", 0);
        Vector(value.CameraOffset, "cameraOffset");
    }

    private static void CheckMirror(MirrorPlane settings)
    {
        if (!(settings.ResolutionScale is >= 0.125f and <= 1) || settings.UpdateInterval < 1)
            throw new ArgumentOutOfRangeException(nameof(settings), "Resolution scale must be 0.125–1 and the update interval at least one frame.");
        if (!(settings.Reflectivity is >= 0 and <= 1) || !(settings.Roughness is >= 0 and <= 1)
            || !(settings.Distortion is >= 0 and <= 0.25f))
            throw new ArgumentOutOfRangeException(nameof(settings), "Reflectivity and roughness must be 0–1, and distortion 0–0.25.");
    }

    private static void CheckMaterial(Node node, SurfaceSettings settings, ProjectAssets assets)
    {
        if (!HasMesh(node)) throw new ArgumentException("A material requires a mesh in this node.");
        assets.ValidateMaterial(settings);
    }

    private static void CheckAnimator(Node node, AnimatorSettings settings, ProjectAssets assets)
    {
        Range(settings.StartTime, "startTime", 0);
        Range(settings.Speed, "speed", 0);
        if (!Enum.IsDefined(settings.Culling)) throw new ArgumentException("Unknown animator culling.");
        Animator.Validate(settings.UpdateRates);
        if (settings.Controller is { Length: > 0 } controller) assets.ReadAnimatorController(controller);
        if (settings.ClipIndex < -1) throw new ArgumentException("clipIndex must be -1 for the rest pose or a zero-based clip index.");
        var source = settings.Asset ?? node.Components?.SpriteRig?.Rig;
        var model = settings.Asset is { } asset ? assets.Read(asset) : RigEditing.ModelOf(node, assets);
        if (model is not null && settings.ClipIndex >= model.Animations.Count)
            throw new ArgumentException($"Asset '{source}' has {model.Animations.Count} animations.");
        if (model is null && node.Components?.SpriteRig is null && (settings.ClipIndex != -1 || settings.Clip is not null)) throw new ArgumentException("Select a model before selecting a clip.");
        CheckAnimatorBlending(settings, model, assets);
        AnimatorConstraintEditing.Check(settings, model);
    }

    private static void CheckAnimatorBlending(AnimatorSettings settings, ImportedModel? model, ProjectAssets assets)
    {
        var spaces = settings.BlendSpaces ?? [];
        var layers = settings.Layers ?? [];
        if (!Enum.IsDefined(settings.RootMotion)) throw new ArgumentException("Unknown root motion mode.");
        Distinct("blend space", spaces.Select(space => space.Name));
        Distinct("layer", layers.Select(layer => layer.Name).Prepend("Base"));
        Distinct("parameter", (settings.Parameters ?? []).Select(parameter => parameter.Name));
        foreach (var parameter in settings.Parameters ?? []) Range(parameter.Value, parameter.Name, float.MinValue);
        foreach (var space in spaces)
        {
            if (string.IsNullOrWhiteSpace(space.ParameterX)) throw new ArgumentException($"Blend space '{space.Name}' needs a parameter.");
            if (space.Points is not { Length: > 0 }) throw new ArgumentException($"Blend space '{space.Name}' needs a clip.");
            foreach (var point in space.Points)
            {
                Range(point.X, "x", float.MinValue);
                Range(point.Y, "y", float.MinValue);
                CheckClip(point.Clip);
            }
        }
        CheckMotion(settings.BlendSpace, clips: false);
        if (settings.Clip is { } start) CheckClip(start);
        foreach (var layer in layers)
        {
            Range(layer.Weight, "weight", 0, 1);
            Range(layer.Speed, "speed", 0);
            CheckMotion(layer.Motion, clips: true);
            foreach (var bone in layer.Mask ?? []) CheckBone(bone);
        }
        if (settings.RootBone is { } root) CheckBone(root);

        void CheckMotion(string? motion, bool clips)
        {
            if (motion is null || spaces.Any(space => space.Name == motion)) return;
            if (clips && AnimationLibrary.Split(motion) is not null) CheckClip(motion);
            else if (!clips || model is not null && model.Animations.All(clip => clip.Name != motion))
                throw new ArgumentException($"There is no {(clips ? "clip or " : "")}blend space '{motion}'.");
        }

        void CheckClip(string name)
        {
            if (model is null || model.Animations.Any(clip => clip.Name == name)) return;
            if (AnimationLibrary.Split(name) is null) throw new ArgumentException($"The model has no clip '{name}'.");
            if (assets.SharedClipProblem(name, model) is { } problem) throw new ArgumentException(problem);
        }

        void CheckBone(string bone)
        {
            if (model is not null && model.Nodes.All(node => node.Name != bone)) throw new ArgumentException($"The model has no bone '{bone}'.");
        }

        static void Distinct(string kind, IEnumerable<string> names)
        {
            var seen = new HashSet<string>();
            foreach (var name in names)
                if (string.IsNullOrWhiteSpace(name) || !seen.Add(name)) throw new ArgumentException($"Each {kind} needs a name of its own; '{name}' does not work.");
        }
    }

    private static void CheckTween(Node node, TweenSettings value)
    {
        if (!Enum.IsDefined(value.Target) || !Enum.IsDefined(value.Ease)) throw new ArgumentException("Unknown tween target or easing.");
        if (node.Components?.Body?.Motion == BodyMotion.Dynamic || node.Components?.Character is not null)
            throw new ArgumentException("A transform tween needs a kinematic body or no body.");
        Range(value.Duration, "duration", 0.001f);
        Range(value.Delay, "delay", 0);
        Range(value.Repeat, "repeat", -1, 100000);
        Vector(value.To, "to");
        if (value.Curve is null || value.Curve.Length > 256)
            throw new ArgumentException("Use an empty curve or up to 256 easing keyframes.");
        foreach (var key in value.Curve)
        {
            Range(key.Time, "key time", 0, 1);
            Range(key.Value, "key value", -1000, 1000);
            Range(key.InTangent, "in tangent", -1000, 1000);
            Range(key.OutTangent, "out tangent", -1000, 1000);
            if (!Enum.IsDefined(key.Interpolation) || !Enum.IsDefined(key.Tangents))
                throw new ArgumentException("Unknown curve interpolation or tangent mode.");
        }
        if (value.Curve.Length > 0 && (value.Curve.Length < 2 || value.Curve.Select(key => key.Time).Distinct().Count() != value.Curve.Length))
            throw new ArgumentException("A custom easing curve needs at least two keys with distinct times.");
    }

    private static void CheckWidget(UiWidgetSettings value, ProjectAssets assets)
    {
        if (!Enum.IsDefined(value.Kind) || !Enum.IsDefined(value.Horizontal) || !Enum.IsDefined(value.Vertical)
            || !Enum.IsDefined(value.Orientation) || !Enum.IsDefined(value.LabelStyle))
            throw new ArgumentException("Unknown widget kind, alignment, orientation or label style.");
        Range(value.Width, "width", 0, 100000);
        Range(value.Height, "height", 0, 100000);
        Range(value.Grow, "grow", 0, 1000);
        Range(value.Columns, "columns", 1, 32);
        Range(value.Spacing, "spacing", 0, 1000);
        Range(value.Min, "min", -100000, 100000);
        Range(value.Max, "max", value.Min + 0.0001f, 100000);
        Range(value.Value, "value", value.Min, value.Max);
        Range(value.Step, "step", 0, 100000);
        Range(value.Margin.X, "left margin", 0, 10000);
        Range(value.Margin.Y, "top margin", 0, 10000);
        Range(value.Margin.Z, "right margin", 0, 10000);
        Range(value.Margin.W, "bottom margin", 0, 10000);
        Color(value.Tint, "tint");
        if (value.Options is null || value.Options.Length > 256 || value.Options.Any(item => item is null || item.Length > 256))
            throw new ArgumentException("Provide at most 256 option labels of 256 characters each.");
        Range(value.Selected, "selected", -1, value.Options.Length - 1);
        if (value.Control is { } control && (control.Length > 64 || control != control.Trim()))
            throw new ArgumentException("The name of a touch control has up to 64 characters and no spaces at its ends.");
        if (value.Image is { } image) assets.ValidateImage(image);
        if (value.Skin is { } skin)
        {
            assets.ValidateImage(skin);
            Range(value.SkinBorders.X, "skin left", 0, 10000);
            Range(value.SkinBorders.Y, "skin top", 0, 10000);
            Range(value.SkinBorders.Z, "skin right", 0, 10000);
            Range(value.SkinBorders.W, "skin bottom", 0, 10000);
        }
    }

    private static void CheckPaint(Node node, SurfacePaintSettings settings, ProjectAssets assets)
    {
        if (!HasMesh(node)) throw new ArgumentException("Texture painting needs a node with a mesh and UVs.");
        Range(settings.Resolution, "resolution", 16, 2048);
        Color(settings.Background, "background");
        Range(settings.Background.X, "background red", 0, 1);
        Range(settings.Background.Y, "background green", 0, 1);
        Range(settings.Background.Z, "background blue", 0, 1);
        if (settings.Source is { } source) assets.ValidateImage(source);
        foreach (var stroke in settings.Strokes ?? []) TexturePainting.Brush(stroke);
    }

    private static void CheckDynamicLayers(Node node, DynamicLayersSettings settings, ProjectAssets assets)
    {
        if (!HasMesh(node)) throw new ArgumentException("Dynamic layers need a node with a mesh.");
        settings.Validate();
        foreach (var layer in settings.Layers)
        {
            if (layer.Texture is not { } texture) continue;
            if (!File.Exists(assets.TextureFile(texture)))
                throw new ArgumentException($"The texture '{texture}' of layer '{layer.Name}' is not in Assets.");
            assets.ValidateImage(texture);
        }
    }

    private static void Color(Vector4 color, string name)
    {
        Range(color.X, name, 0);
        Range(color.Y, name, 0);
        Range(color.Z, name, 0);
        Range(color.W, name, 0, 1);
    }

    private static void CheckCable(Node node, CableSettings settings)
    {
        settings.Validate();
        foreach (var id in new[] { settings.StartNode, settings.EndNode })
            if (id is not null && FindReference(node, id) is null) throw new ArgumentException("The cable hangs on a node that is not in the scene.");
    }

    private static bool HasMesh(Node node) => node.Components is { MeshRenderer: { } renderer } components
        && (renderer.Mesh is not null || components.Path is { Geometry: not PathGeometry.None } || components.Cable is not null);

    /// <summary>The component that replaces the node's Mesh Renderer mesh, or null when the authored mesh is drawn.</summary>
    public static string? MeshDriver(NodeComponents? components) => components switch
    {
        { Cloth: not null } => "Cloth",
        { SoftBody: not null } => "Soft body",
        { Water.Shape: WaterShape.Mesh } => "Water",
        { Path.Geometry: not PathGeometry.None } => "Spline path",
        { Cable: not null } => "Cable",
        _ => null,
    };

    /// <summary>
    /// What Add component does: attaches <paramref name="type"/> with its default preset or the built-in defaults, or throws
    /// what the defaults lack.
    /// </summary>
    public static object AddDefault(Node node, ComponentType type, ProjectAssets assets)
    {
        if (Unavailable(node, type, assets) is { } reason) throw new ArgumentException(reason);
        return Set(node, type, InitialPatch(node, type), assets);
    }

    /// <summary>
    /// Patches the component, or attaches it with <paramref name="patch"/> over the project's default preset. A default
    /// preset that does not fit the node gives way to the built-in defaults.
    /// </summary>
    public static object Set(Node node, ComponentType type, JsonObject patch, ProjectAssets assets)
    {
        if (type.Get(node) is TilemapSettings map) patch = TilemapEditing.KeepTiles(map, patch);
        if (type.Get(node) is not null || ComponentPresets.DefaultFor(type, assets) is not { } preset) return type.Set(node, patch, assets);
        try { return type.Set(node, Over(preset.Values, patch), assets); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Throws again when the patch itself is at fault.
            var settings = type.Set(node, patch, assets);
            Log.Warning($"Preset '{preset.Name}' does not fit {node.Name}, which got the built-in defaults: {error.GetBaseException().Message}");
            return settings;
        }
    }

    /// <summary>Writes <paramref name="values"/> to every node, attaching the component where it is missing.</summary>
    public static void Apply(IReadOnlyList<Node> nodes, ComponentType type, JsonObject values, ProjectAssets assets)
    {
        foreach (var node in nodes)
        {
            try
            {
                if (type.Get(node) is not null) type.Set(node, type.Get(node) is TilemapSettings map ? TilemapEditing.KeepTiles(map, values) : values, assets);
                else if (Conflict(node, type) is { } reason) throw new ArgumentException(reason);
                else type.Set(node, Over(InitialPatch(node, type), values), assets);
            }
            catch (Exception error) when (nodes.Count > 1 && error is not OutOfMemoryException)
            {
                throw new ArgumentException($"{node.Name}: {error.GetBaseException().Message}", error);
            }
        }
    }

    private static JsonObject Over(JsonObject values, JsonObject patch)
    {
        var result = values.DeepClone().AsObject();
        foreach (var (key, value) in patch)
            if (value is JsonObject changes && result[key] is JsonObject whole)
                foreach (var (member, change) in changes) whole[member] = change?.DeepClone();
            else result[key] = value?.DeepClone();
        return result;
    }

    /// <summary>
    /// What Add component changes in the defaults: a nav agent starts where it stands, and a follower points at the
    /// scene's first spline when the node has none of its own.
    /// </summary>
    private static JsonObject InitialPatch(Node node, ComponentType type)
    {
        var root = node;
        while (root.Parent is { } parent) root = parent;
        return type.Name switch
        {
            "navAgent" => new() { ["destination"] = JsonSerializer.SerializeToNode(node.WorldMatrix.Translation, Workspace.Json) },
            "shadowCaster2D" => Light2DEditing.InitialCaster(node),
            "follower" => Reference("pathNode", other => other != node && other.Components?.Path is not null
                && !SceneEditing.Traverse(node).Contains(other)),
            _ => [],
        };

        JsonObject Reference(string field, Func<Node, bool> match) =>
            Scene.AuthoredNodes(root).FirstOrDefault(match) is { } target ? new() { [field] = target.Id.ToString() } : [];
    }

    /// <summary>The Add component menu groups, in menu order.</summary>
    public static readonly string[] Categories = ["Rendering", "Lighting", "Effects", "Physics", "Animation", "Navigation", "Audio and video", "UI", "Gameplay"];

    /// <summary>Every component type grouped by <see cref="Categories"/>, the order of the menu and of a node's component list.</summary>
    public static ComponentType[] MenuOrder => field ??= [.. Types.OrderBy(type => Array.IndexOf(Categories, Category(type)))];

    public static string Category(ComponentType type) => type.Name switch
    {
        "meshRenderer" or "sprite" or "spriteRig" or "tilemap" or "material" or "decal" or "projector" or "mirror" or "camera" or "camera2D" or "virtualCamera" or "cameraShakeSource" or "worldText" or "paint" or "dynamicLayers" or "postVolume" or "reflectionProbe" => "Rendering",
        "directionalLight" or "pointLight" or "spotLight" or "areaLight" or "light2D" or "shadowCaster2D" => "Lighting",
        "particles" or "trail" or "flame" or "electricArc" or "water" or "ripple" or "weatherRegion" => "Effects",
        "body" or "colliders" or "breakable" or "joint" or "character" or "ragdoll" or "characterRagdoll" or "vehicle" or "cloth" or "softBody" or "fluid" or "forceZone" or "cable" or "windZone" or "rigidBody2D" or "joint2D" or "character2D" => "Physics",
        "animator" or "springBones" or "morphTargets" or "hitboxes" or "spriteAnimator" or "tween" or "path" or "follower" => "Animation",
        "navAgent" => "Navigation",
        "audio" or "acousticZone" or "video" => "Audio and video",
        "widget" or "worldCanvas" => "UI",
        "saveable" or "photoMode" or "stateMachine" or "behaviourTree" or "dialogue" or "subtitles" or "cutscene" => "Gameplay",
        _ => throw new ArgumentException($"Component '{type.Name}' has no Add component group."),
    };

    /// <summary>The nodes that lack <paramref name="type"/>: the ones Add component changes.</summary>
    public static Node[] Lacking(IEnumerable<Node> nodes, ComponentType type) => [.. nodes.Where(node => type.Get(node) is null)];

    /// <summary>Why the menu cannot add <paramref name="type"/> to the selection: every node has it, or one that lacks it cannot take it.</summary>
    public static string? Unavailable(IReadOnlyList<Node> nodes, ComponentType type, ProjectAssets assets)
    {
        if (nodes.Count == 1) return Unavailable(nodes[0], type, assets);
        var lacking = Lacking(nodes, type);
        if (lacking.Length == 0) return "Already on every selected object.";
        return lacking.Select(node => Unavailable(node, type, assets) is { } reason ? $"{node.Name}: {reason}" : null).FirstOrDefault(reason => reason is not null);
    }

    /// <summary>
    /// Why <paramref name="type"/> cannot be added to <paramref name="node"/> as it stands, or null when it can.
    /// Mirrors the validators, so the Add component menu explains a refusal before the user picks the entry,
    /// and ends with the validators themselves, so every entry the menu offers can be added.
    /// </summary>
    public static string? Unavailable(Node node, ComponentType type, ProjectAssets assets)
    {
        if (type.Get(node) is not null) return "Already on this node.";
        if (Conflict(node, type) is { } reason) return reason;
        try
        {
            _ = type.Validated(node, InitialPatch(node, type), assets);
            return null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return error.GetBaseException().Message;
        }
    }

    /// <summary>What on the node or in the scene rules out <paramref name="type"/>, whatever its settings.</summary>
    private static string? Conflict(Node node, ComponentType type)
    {
        var components = node.Components ?? new();
        if (type.Name is "cloth" or "softBody" && SurfaceDriver(components) is { } surface)
            return $"{surface} already drives this node's surface.";
        return type.Name switch
        {
            "directionalLight" or "pointLight" or "spotLight" or "areaLight" when LightKind(components) is { } light =>
                $"{light} is on this node; a node holds one light.",
            "material" or "paint" or "dynamicLayers" when !HasMesh(node) => "Needs a Mesh renderer with a mesh.",
            "body" or "character" or "vehicle" or "ragdoll" when components is { RigidBody2D: not null } or { Character2D: not null } =>
                "This node moves in 2D; use another node.",
            "rigidBody2D" or "character2D" => Conflict2D(components, type.Name),
            "body" when components.Character is not null => "Character controller has its own collider.",
            "colliders" when CompoundShapes.BodyOf(node) is null => "Needs a Physics body on this node or above it.",
            "character" when components.Body is not null => "Physics body is on this node; use a child node.",
            "vehicle" when components is { Body: not null } or { Character: not null } or { Ragdoll: not null } =>
                "A vehicle builds its own body: remove Physics body, Character controller or Humanoid ragdoll.",
            "body" or "character" or "ragdoll" when components.Vehicle is not null => "The Vehicle builds its own body.",
            "spriteAnimator" when components.Sprite is null => "Needs a Sprite on this node.",
            "camera2D" when components.Camera is null => "Needs a Camera on this node.",
            "joint" when components.Body is not { Motion: not BodyMotion.Static } => "Needs a dynamic or kinematic Physics body on this node.",
            "virtualCamera" when components.Camera is not null => "Put it on its own node: it drives the main camera.",
            "camera" when components.VirtualCamera is not null => "Put it on its own node: the Virtual camera drives the main camera.",
            "ripple" when !Scene.AuthoredNodes(Root(node)).Any(other => other.Components?.Water is not null) => "Needs Water on this or another node.",
            "follower" when !InitialPatch(node, type).ContainsKey("pathNode") => "Needs a Spline path on another node.",
            _ => null,
        };

        static string? LightKind(NodeComponents components) => components switch
        {
            { DirectionalLight: not null } => "Directional light",
            { PointLight: not null } => "Point light",
            { SpotLight: not null } => "Spot light",
            { AreaLight: not null } => "Area light",
            _ => null,
        };

        static string? SurfaceDriver(NodeComponents components) => components switch
        {
            { Cloth: not null } => "Cloth",
            { SoftBody: not null } => "Soft body",
            { Water.Shape: WaterShape.Mesh } => "Water",
            _ => null,
        };

        static Node Root(Node node)
        {
            while (node.Parent is { } parent) node = parent;
            return node;
        }
    }

    /// <summary>The inspector label of a camelCase setting, in sentence case like the rest of the editor: <c>rayMask</c> reads "Ray mask".</summary>
    public static string FieldLabel(ComponentType type, string name)
    {
        var key = $"{type.Name}.{name}";
        var label = key switch
        {
            "vehicle.maxSteerDegrees" => "Max steer",
            "animator.play" => "Play on start",
            "animator.culling" => "When not seen",
            "animator.holdPose" => "Hold between poses",
            "spriteAnimator.play" => "Play on start",
            "meshRenderer.lodBias" => "Level of detail bias",
            "meshRenderer.forcedLod" => "Forced level of detail",
            "springBones.ground" => "Stay above ground",
            "springBones.windInfluence" => "Scene wind",
            "spriteAnimator.clip" => "Start clip",
            "spriteRig.rig" => "Rig",
            "camera2D.targetNode" => "Follow",
            "camera2D.pixelPerfect" => "Pixel perfect",
            "camera2D.upscale" => "Draw at art resolution",
            "camera2D.confine" => "Keep inside bounds",
            "animator.rootMotionVertical" => "Root motion up and down",
            "vehicle.peakTorqueRpm" => "Peak torque at",
            "vehicle.redlineRpm" => "Redline",
            "electricArc.refreshSeconds" => "Refresh",
            "navAgent.turnSpeed" => "Turn responsiveness",
            "water.waves" => "Wave model",
            "water.preset" => "Ocean model",
            "water.windDirectionDegrees" => "Wind direction",
            "water.flowRate" => "Flow cycles",
            "water.density" => "Water density",
            "water.currentDirectionDegrees" => "Current direction",
            "virtualCamera.lookAtNode" => "Look at",
            "virtualCamera.followNode" => "Follow",
            "virtualCamera.space" => "Offset turns with",
            "virtualCamera.dollyToTarget" => "Ride beside the target",
            "virtualCamera.screenPosition" => "Target on screen (0–1)",
            "virtualCamera.deadZone" => "Dead zone (0–1)",
            "virtualCamera.softZone" => "Soft zone (0–1)",
            "virtualCamera.dollyPosition" => "Dolly position (0–1)",
            "cameraShakeSource.onAppear" => "Shake when it appears",
            "forceZone.layerMask" => "Body layers",
            "stateMachine.autoStart" or "behaviourTree.autoStart" => "Start with the scene",
            "behaviourTree.loop" => "Begin again at the end",
            "dialogue.asset" => "Dialogue file",
            "dialogue.startAt" => "Start at node",
            "dialogue.trigger" => "Starts",
            "dialogue.actorNode" => "Player",
            "dialogue.action" => "Input action",
            "dialogue.key" => "Key without the action",
            "dialogue.prompt" => "Button text",
            "dialogue.promptKey" => "Button text key",
            "dialogue.once" => "Only once",
            "dialogue.presentation" => "Shown as",
            "dialogue.autoAdvance" => "Go on by itself",
            "dialogue.boxWidth" => "Widest box",
            "dialogue.spatialVoice" => "Voices from the node",
            "cutscene.playOnStart" => "Play with the scene",
            "cutscene.skippable" => "Can be skipped",
            "cutscene.blockInput" => "Hold the game's input",
            "cutscene.letterbox" => "Black bars",
            "photoMode.openAction" => "Open with action",
            "photoMode.timeScale" => "Game speed meanwhile",
            "photoMode.subjectNode" => "Player",
            "photoMode.subjectHeight" => "Player's middle",
            "photoMode.allowHideSubject" => "Can hide the player",
            "photoMode.allowPoses" => "Can change the pose",
            "photoMode.allowClips" => "Can record videos",
            "photoMode.collisionLayers" => "Collides with layers",
            "directionalLight.channels" or "pointLight.channels" or "spotLight.channels" or "areaLight.channels" => "Light channels",
            "directionalLight.shadowChannels" or "pointLight.shadowChannels" or "spotLight.shadowChannels" or "areaLight.shadowChannels" => "Casts shadows from",
            "pointLight.profile" or "spotLight.profile" => "Light profile (IES)",
            "pointLight.fogScattering" or "spotLight.fogScattering" => "Scattering in fog",
            "pointLight.useProfileIntensity" or "spotLight.useProfileIntensity" => "Use the profile's candela",
            "cable.startNode" => "Start held by",
            "cable.startFree" => "Start hangs free",
            "cable.endNode" => "End held by",
            "cable.endNodeOffset" => "End offset",
            "cable.endFree" => "End hangs free",
            "cable.length" => "Length, 0 fits the ends",
            "cable.layerMask" => "Collides with layers",
            "cable.breakTension" => "Breaks at, 0 never",
            "cable.in2D" => "Simulate in 2D",
            "cable.metersPerV" => "Texture repeat",
            "forceZone.followWind" or "water.followWind" => "Follow the scene's wind",
            "worldCanvas.blockedBy" => "Blocked by layers",
            "worldCanvas.pixelWidth" => "Resolution X (px)",
            "worldCanvas.pixelHeight" => "Resolution Y (px)",
            "worldCanvas.scale" => "Pixels per unit",
            "worldCanvas.pressAction" => "Press with action",
            "worldCanvas.lockOnPress" => "Lock when pressed",
            "worldCanvas.showPointer" => "Draw the pointer",
            "windZone.layerMask" => "Layers it moves",
            "windZone.gustFrequency" => "Gusts per second",
            "cloth.globalWind" or "particles.globalWind" => "Feel the global wind",
            "reflectionProbe.layerMask" => "Layers in the picture",
            "reflectionProbe.resolution" => "Resolution (px)",
            "reflectionProbe.updateRate" => "Pictures per second",
            "audio.clip" => "Sound",
            "audio.bus" or "video.bus" => "Mixer bus",
            "audio.lowPass" or "acousticZone.lowPass" => "Low-pass",
            "audio.occlusionLowPass" => "Occluded low-pass",
            "audio.occlusionVolume" => "Occluded volume",
            "postVolume.autoExposure" => "Automatic exposure",
            "postVolume.lut" => "Color table",
            "postVolume.lutStrength" => "Color table strength",
            "postVolume.minEv" => "Min EV",
            "postVolume.maxEv" => "Max EV",
            "postVolume.fxaa" => "FXAA",
            "postVolume.autofocus" => "Center autofocus",
            "postVolume.bloomStrength" => "Bloom",
            "postVolume.godRayStrength" => "God rays",
            "postVolume.lensFlareStrength" => "Lens flare",
            "postVolume.fogBeams" => "Fog light beams",
            "postVolume.transparency" => "Blending",
            "postVolume.motionBlurMaxRadius" => "Motion blur radius",
            "fluid.color" => "Tint",
            "body.centerOfMassOffset" => "Center of mass",
            "body.inertiaTensor" => "Inertia",
            "body.maxLinearVelocity" => "Max speed",
            "body.maxAngularVelocity" => "Max spin",
            "rigidBody2D.collidesWith" or "character2D.collidesWith" => "Collides with layers",
            "rigidBody2D.continuous" => "Continuous collision",
            "joint2D.bodyA" => "First body",
            "joint2D.bodyB" => "Second body",
            "joint2D.collideConnected" => "Bodies collide",
            "character2D.coyoteTime" => "Coyote time",
            "fluid.bounds" => "Kill box",
            "fluid.collisionLayers" => "Collides with layers",
            "dynamicLayers.uv" => "UV set",
            "sprite.flipX" => "Flip X",
            "sprite.flipY" => "Flip Y",
            "sprite.lit" => "Take lights",
            "sprite.emissionMap" => "Emission map",
            "light2D.cookie" => "Image",
            "light2D.innerAngle" => "Inner half-angle",
            "light2D.outerAngle" => "Outer half-angle",
            "light2D.sortingLayers" => "Lights layers",
            "light2D.shadowSoftness" => "Light size",
            "shadowCaster2D.sortingLayers" => "Shades layers",
            "sprite.borders" => "Borders left, top, right, bottom",
            "material.shader" => "Custom shader",
            "material.projection" => "Texture projection",
            "material.uvTiling" => "UV tiling",
            "material.uvOffset" => "UV offset",
            "material.uvRotation" => "UV rotation",
            "material.uvScroll" => "UV scroll",
            "material.separateNormalUv" => "Separate normal map UV",
            "material.normalUvTiling" => "Normal UV tiling",
            "material.normalUvOffset" => "Normal UV offset",
            "material.normalUvRotation" => "Normal UV rotation",
            "material.normalUvScroll" => "Normal UV scroll",
            "material.triplanarScale" => "Triplanar tile size",
            _ => UnderwaterEditing.Label(key) ?? FieldLabel(name),
        };
        return InDegrees(type, name) || DegreeFields.Contains(key) ? $"{label} (°)"
            : Units.TryGetValue(key, out var unit) ? $"{label} ({unit})" : label;
    }

    /// <summary>Settings stored in radians that the inspector shows and edits in degrees, like every other angle in the editor.</summary>
    public static bool InDegrees(ComponentType type, string name) => RadianFields.Contains($"{type.Name}.{name}");

    private static readonly HashSet<string> RadianFields =
        ["particles.coneAngle", "particles.fanAngle", "particles.fanThickness", "trail.cornerAngle", "camera.fieldOfView", "virtualCamera.fieldOfView", "virtualCamera.yaw", "virtualCamera.pitch", "spotLight.innerAngle", "spotLight.outerAngle", "light2D.innerAngle", "light2D.outerAngle", "joint.swingY", "joint.swingZ",
            "material.uvRotation", "material.normalUvRotation"];

    private static readonly HashSet<string> DegreeFields =
        ["worldCanvas.curvature", "decal.angleStart", "decal.angleEnd", "projector.fieldOfView", "character.slopeLimit", "character2D.slopeLimit", "vehicle.maxSteerDegrees", "water.windDirectionDegrees", "water.currentDirectionDegrees",
            "postVolume.shutterAngle"];

    /// <summary>The unit each dimensional setting names in its label, in the "Label (unit)" form the rest of the editor uses.</summary>
    private static readonly Dictionary<string, string> Units = new[]
    {
        ("m", "cloth.width cloth.length flame.radius flame.height flame.lightRange flame.softnessDistance audio.referenceDistance "
            + "audio.maxDistance breakable.radius body.radius body.height body.centerOfMassOffset "
            + "joint2D.anchor joint2D.connectedAnchor joint2D.length character2D.radius character2D.height character2D.stepOffset character2D.groundSnap character.radius character.height character.stepOffset trail.minDistance "
            + "trail.maxLength trail.width trail.softnessDistance particles.softnessDistance particles.startSize particles.endSize particles.maxStretch "
            + "electricArc.width electricArc.lightRange vehicle.wheelRadius vehicle.wheelbase vehicle.track vehicle.suspensionTravel "
            + "worldText.size ripple.radius water.size water.shoreBlend water.wetShore path.width path.spacing follower.startDistance projector.near projector.far "
            + "projector.orthographicSize camera.near camera.far camera.orthographicSize decal.fadeStart decal.fadeEnd "
            + "light2D.radius light2D.innerRadius light2D.height light2D.shadowSoftness pointLight.range spotLight.range areaLight.range areaLight.size fluid.size fluid.emissionRadius fluid.particleRadius fluid.bounds "
            + "virtualCamera.near virtualCamera.far virtualCamera.orthographicSize virtualCamera.followOffset virtualCamera.distance virtualCamera.shoulder "
            + "virtualCamera.collisionRadius virtualCamera.dollyStart virtualCamera.dollyEnd virtualCamera.lookAtOffset cameraShakeSource.innerRadius cameraShakeSource.radius "
            + "photoMode.subjectHeight photoMode.maxDistance photoMode.collisionRadius dialogue.distance subtitles.distance "
            + "springBones.groundHeight springBones.teleportDistance forceZone.size forceZone.radius forceZone.height cable.startOffset cable.endOffset cable.endNodeOffset cable.length cable.radius cable.metersPerV windZone.size windZone.radius windZone.height worldCanvas.width worldCanvas.height worldCanvas.reach worldCanvas.updateDistance acousticZone.size acousticZone.radius acousticZone.blend "
            + "camera2D.offset camera2D.deadZone camera2D.lookAheadLimit camera2D.boundsMin camera2D.boundsMax postVolume.size postVolume.radius postVolume.blendDistance postVolume.focusDistance weatherRegion.size weatherRegion.radius weatherRegion.blendDistance "
            + "reflectionProbe.size reflectionProbe.radius reflectionProbe.offset reflectionProbe.blendDistance reflectionProbe.projectionSize "
            + "reflectionProbe.projectionOffset reflectionProbe.nearDistance reflectionProbe.farDistance"),
        ("mm", "postVolume.focalLength"),
        ("f-stop", "postVolume.aperture"),
        ("stops", "postVolume.exposureCompensation"),
        ("s", "character2D.coyoteTime character2D.jumpBuffer particles.lifetimeMin particles.lifetimeMax particles.velocityStretch trail.maxAge tween.duration tween.delay ripple.interval characterRagdoll.reactionTime characterRagdoll.getUpAfter characterRagdoll.getUpTime breakable.debrisLifetime breakable.debrisFade "
            + "electricArc.refreshSeconds model.startTime animator.startTime fluid.lifetime acousticZone.reverbDecay weatherRegion.transitionSeconds "
            + "virtualCamera.damping virtualCamera.headingDamping virtualCamera.collisionReturn virtualCamera.aimDamping cameraShakeSource.seconds "
            + "camera2D.lookAhead camera2D.lookAheadSmoothing camera2D.smoothing subtitles.delay"),
        ("m/s", "character2D.moveSpeed character2D.jumpSpeed character2D.maxFallSpeed particles.speedMin particles.speedMax character.jumpSpeed character.moveSpeed follower.speed navAgent.speed "
            + "photoMode.moveSpeed virtualCamera.dollySpeed water.windSpeed ripple.strength fluid.emissionSpeed body.maxLinearVelocity water.currentSpeed springBones.wind forceZone.maxSpeed cable.wind windZone.strength windZone.lift windZone.pull"),
        ("rad/s", "body.maxAngularVelocity"),
        ("m²/s²", "body.sleepThreshold"),
        ("kg·m²", "body.inertiaTensor"),
        ("1/s", "postVolume.adaptationSpeedUp postVolume.adaptationSpeedDown water.flowRate water.linearDrag water.angularDrag"),
        ("kg/m³", "water.density body.buoyancyDensity body.density breakable.density"),
        ("1/m", "water.absorption fluid.absorption"),
        ("particles/s", "fluid.emissionRate"),
        ("m/s²", "character2D.acceleration character2D.airAcceleration"),
        ("N", "character2D.pushForce joint2D.breakForce cable.stiffness cable.breakTension"),
        ("kg/m", "cable.massPerMeter"),
        ("N·s", "breakable.strength characterRagdoll.knockdownImpulse characterRagdoll.reactionImpulse"),
        ("kg", "rigidBody2D.mass character2D.mass body.mass vehicle.mass"),
        ("K", "flame.temperature"),
        ("N·m", "vehicle.peakTorque vehicle.brakeTorque vehicle.handbrakeTorque"),
        ("rpm", "vehicle.peakTorqueRpm vehicle.redlineRpm"),
        ("Hz", "joint2D.frequency audio.lowPass audio.occlusionLowPass acousticZone.lowPass"),
        ("px", "postVolume.motionBlurMaxRadius camera.outputWidth camera.outputHeight sprite.borders shadowCaster2D.tolerance camera2D.referenceWidth camera2D.referenceHeight"),
        ("texels", "dynamicLayers.resolution"),
        ("m", "material.triplanarScale"),
        ("tiles/s", "material.uvScroll material.normalUvScroll"),
    }.SelectMany(group => group.Item2.Split(' ').Select(key => (key, unit: group.Item1))).ToDictionary(pair => pair.key, pair => pair.unit);

    public static string FieldLabel(string name)
    {
        if (name == "CatmullRom") return "Catmull-Rom";
        if (name == nameof(TextureProjection.Uv)) return "UV";
        var words = System.Text.RegularExpressions.Regex.Split(name, "(?<=[a-z0-9])(?=[A-Z])");
        return string.Join(' ', words.Select((word, index) => index == 0 ? char.ToUpperInvariant(word[0]) + word[1..]
            : word.Length > 1 && word.All(char.IsUpper) ? word : word.ToLowerInvariant()));
    }

    /// <summary>A label inside a sentence, such as the name of an undo step: "Max steer" reads "max steer", and "AO radius" stays.</summary>
    public static string InSentence(string label) =>
        label.Length > 1 && char.IsUpper(label[1]) ? label : char.ToLowerInvariant(label[0]) + label[1..];

    /// <summary>The label of a field inside a sentence, without its unit.</summary>
    public static string FieldInSentence(ComponentType type, string field) => InSentence(FieldLabel(type, field).Split(" (")[0]);

    /// <summary>A readable name for a Mesh Renderer mesh or material key: <c>builtin:Cube</c> reads "Cube (built-in)".</summary>
    public static string AssetKeyLabel(string? key) => key switch
    {
        null => "None",
        _ when key.StartsWith("builtin:", StringComparison.Ordinal) => $"{key["builtin:".Length..]} (built-in)",
        _ when key.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal) =>
            key[MaterialAssets.Prefix.Length..].Replace(".material.json", "", StringComparison.OrdinalIgnoreCase),
        _ => key,
    };

    private static void CheckBreakable(BreakableSettings settings, ProjectAssets assets)
    {
        settings.Validate();
        // Anything else is a name that a script registers.
        if (settings.Fracture is { } fracture && ProjectAssets.IsFracture(fracture)) assets.ReadFracture(fracture);
        if (settings.InteriorMaterial is { Length: > 0 } inside) CheckMeshRenderer(new() { Material = inside }, assets);
        if (settings.Surface is { } surface && ProjectAssets.IsSurfaceType(surface)) assets.ReadSurfaceType(surface);
    }

    private static void CheckMeshRenderer(MeshRendererSettings settings, ProjectAssets assets)
    {
        if (settings.Mesh is { } mesh)
        {
            if (mesh.StartsWith("builtin:", StringComparison.Ordinal))
            {
                if (!SceneEditing.Primitives.Skip(1).Contains(mesh[8..], StringComparer.Ordinal))
                    throw new ArgumentException($"Unknown built-in mesh '{mesh}'.");
            }
            else if (!mesh.StartsWith("glb:", StringComparison.Ordinal) || mesh.IndexOf('#') is var hash && hash < 5)
                throw new ArgumentException($"Use a builtin: or glb: mesh key, not '{mesh}'.");
            else if (ProjectAssets.FirstCheck(mesh[..hash])) _ = assets.Read(mesh[4..hash]);
        }
        if (settings.Overrides is { } overrides) assets.ValidateOverrides(overrides);
        Range(settings.LodBias, "lodBias", 0);
        if (settings.ForcedLod is < 0) throw new ArgumentException("forcedLod must be 0 for the full mesh, a level after it, or null.");
        if (settings.Material is { } material)
        {
            if (material.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal))
            {
                if (ProjectAssets.FirstCheck(material)) assets.ReadMaterial(material[MaterialAssets.Prefix.Length..]);
            }
            else if (material.StartsWith("builtin:", StringComparison.Ordinal) && material is not ("builtin:Ground" or "builtin:Default"))
                throw new ArgumentException($"Unknown built-in material '{material}'.");
            else if (!material.StartsWith("builtin:", StringComparison.Ordinal) && !material.StartsWith("glb:", StringComparison.Ordinal))
                throw new ArgumentException($"Use a builtin:, glb: or {MaterialAssets.Prefix} material key, not '{material}'.");
        }
    }

    private static void Vector(Vector3 vector, string name)
    {
        Range(vector.X, name, -float.MaxValue);
        Range(vector.Y, name, -float.MaxValue);
        Range(vector.Z, name, -float.MaxValue);
    }

    private static void Range(float value, string name, float minimum, float maximum = float.MaxValue)
    {
        if (!float.IsFinite(value) || value < minimum || value > maximum)
            throw new ArgumentException($"{name} is outside the supported range [{minimum}, {maximum}].");
    }
}
