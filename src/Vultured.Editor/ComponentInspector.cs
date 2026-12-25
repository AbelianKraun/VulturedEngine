using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Animation;
using Vultured.Physics;
using Vultured.Splines;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private readonly ComponentAccordions _componentAccordions = new();
    private readonly List<ComponentCard> _componentCards = [];
    private string _componentSearch = "";

    /// <summary>What differs between the selected nodes in the component being drawn; empty for a single node and for an asset.</summary>
    private IReadOnlySet<string> _mixedFields = new HashSet<string>();

    private void DrawComponents(IReadOnlyList<Node> nodes)
    {
        var compact = ImGui.GetContentRegionAvail().X < 200 * Scale;
        var width = compact ? EditorWidgets.RowHeight : EditorWidgets.ToolbarWidth(EditorIcon.Plus, "Add") / Scale;
        EditorWidgets.Section(EditorIcon.Layers, "Components", width + ImGui.GetStyle().ItemSpacing.X / Scale);
        ImGui.SameLine();
        if (compact ? EditorWidgets.IconButton(EditorIcon.Plus, "Add component") : EditorWidgets.Toolbar(EditorIcon.Plus, "Add"))
        {
            _componentSearch = "";
            ImGui.OpenPopup("Components");
        }
        DrawAddComponentMenu(nodes);
        if (_componentCards.Count > 0 && !_componentCards[0].Nodes.SequenceEqual(nodes.Select(node => node.Id)))
        {
            _componentCards.Clear();
            _curveKey = -1;
            _curveDragRange = null;
        }
        // A drag or a typed value is one undo step: it ends when no field is active any more.
        if (!ImGui.IsAnyItemActive()) _componentCards.ForEach(card => card.EndGesture());
        var partial = new List<string>();
        foreach (var type in ComponentEditing.MenuOrder)
        {
            var missing = nodes.Count(node => type.Get(node) is null);
            if (missing > 0)
            {
                if (missing < nodes.Count) partial.Add(type.Label);
                continue;
            }
            ImGui.PushID(type.Name);
            DrawComponent(nodes, ComponentCardFor(nodes, type));
            ImGui.PopID();
        }
        if (partial.Count > 0) EditorWidgets.EmptyState($"Not on every selected object: {string.Join(", ", partial)}.");
    }

    private ComponentCard ComponentCardFor(IReadOnlyList<Node> nodes, ComponentType type)
    {
        if (_componentCards.Find(card => card.Type == type) is { } existing) return existing;
        var card = new ComponentCard([.. nodes.Select(node => node.Id)], type);
        _componentCards.Add(card);
        return card;
    }

    /// <summary>
    /// The accordion of one component: its header with the "⋯" menu, and its fields while it is open. With several nodes it
    /// shows the values of the first, a dash where the others differ, and writes to all of them.
    /// </summary>
    private void DrawComponent(IReadOnlyList<Node> nodes, ComponentCard card)
    {
        var node = nodes[0];
        var single = nodes.Count == 1;
        var current = card.Type;
        var open = _componentAccordions.IsOpen(current);
        var title = current.Name == "meshRenderer" && ComponentEditing.MeshDriver(node.Components) is { } meshDriver
            ? $"{current.Label}  (mesh driven by {meshDriver})" : current.Label;
        var top = ImGui.GetCursorScreenPos();
        EditorWidgets.Accordion(ComponentIcon(current), title, ref open, "Component actions", out var actions, out _);
        if (_revealComponent == current)
        {
            _revealComponent = null;
            ImGui.SetScrollHereY(0);
        }
        MarkOverride(top, nodes, $"components/{current.Section}");
        _componentAccordions.Set(current, open);
        if (actions) ImGui.OpenPopup("Component actions");
        if (EditorWidgets.BeginPopup("Component actions"))
        {
            DrawComponentClipboard(nodes, current);
            DrawPresetMenu(nodes, current);
            DrawOverrideMenu(nodes, $"components/{current.Section}");
            ImGui.Separator();
            if (ImGui.MenuItem("Remove component")) Try(() => Mutate($"Remove {current.Label} from {MixedValues.Subject(nodes)}", () =>
            {
                foreach (var each in nodes) current.Remove(each);
                BindEdited();
                _componentCards.Remove(card);
            }, nodes: nodes));
            ImGui.EndPopup();
        }
        // Remove component may have just taken the component away.
        if (!open || nodes.Any(each => current.Get(each) is null) || card.Read(nodes) is not { } settings) return;

        ImGui.Spacing();
        if (current.DataType == typeof(MirrorPlane))
            ImGui.TextWrapped("Use a Plane mesh facing local +Y. Distortion uses the Surface material's normal map.");
        if (current.DataType == typeof(DecalSettings))
            ImGui.TextWrapped("Local +Z faces the receiver normal. Use -1 to preserve roughness or metallic, and 0 for Fade end to disable distance fade.");
        if (current.DataType == typeof(MeshRendererSettings) && ComponentEditing.MeshDriver(node.Components) is { } driver)
            EditorWidgets.WrappedText(driver switch
            {
                "Spline path" => "The Spline path generates this mesh; the material below still applies.",
                "Water" => "Water draws this mesh as its surface, so the material below is not used.",
                "Cable" => "The Cable draws its tube here in place of a mesh, with the material below.",
                _ => $"{driver} replaces this mesh with its simulated surface in Play mode. The material below still applies.",
            });
        if (single && current.DataType == typeof(MeshRendererSettings) && node.MeshRenderer?.Mesh is { IsEditable: true } runtimeMesh)
            EditorWidgets.WrappedText($"A script draws a runtime mesh here: {runtimeMesh.VertexCount} vertices, {runtimeMesh.IndexCount / 3} triangles, " +
                $"{runtimeMesh.Usage.ToString().ToLowerInvariant()}. App.SaveMeshAsset keeps it as a .glb under Assets.");
        if (single && current.DataType == typeof(MeshRendererSettings) && node.MeshRenderer is { Mesh: { Lods: { Count: > 0 } lods } mesh } renderer)
            EditorWidgets.WrappedText(FormattableString.Invariant($"Levels of detail: {mesh.IndexCount / 3:N0}, {string.Join(", ", lods.Select(lod => lod.Triangles.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)))} triangles. Level {renderer.Lod} is drawn."));
        if (current.DataType == typeof(ProjectorSettings))
            ImGui.TextWrapped("Projects along local −Z. Aspect 0 uses the image dimensions. Intensity is in candela (perspective) or lux (orthographic). Add a Video player to this node for playback in Play mode.");
        if (single && current.DataType == typeof(DirectionalLightSettings))
            EditorWidgets.WrappedText(_editScene.SunNode is { } sun && sun != node
                ? $"'{sun.Name}' comes first in the hierarchy and drives the sun; this light is ignored."
                : "Shines along local −Z from infinitely far away; the node's position does not matter.");
        if (current.DataType == typeof(SpotLightSettings))
            ImGui.TextWrapped("Shines along local −Z. Shadow softness is the radius of the lamp in metres.");
        if (current.DataType == typeof(Light2DSettings))
            ImGui.TextWrapped("Lights the sprites and tilemaps with Take lights on, in the world's XY plane. It does not light meshes. Light size softens its shadows.");
        if (current.DataType == typeof(ShadowCaster2DSettings))
            ImGui.TextWrapped("Blocks the 2D lights. Self shadow shades the inside of the outline too; without it the shadow starts behind the caster.");
        if (current.DataType == typeof(AreaLightSettings))
            ImGui.TextWrapped("Shines along local −Z. Turn off Show plane to hide the rectangle while keeping its light and highlights. Shadow softness multiplies the size of the rectangle.");
        if (single && current.Name == "camera" && settings["main"]?.GetValue<bool>() == true && _editScene.MainCameraNode is { } main && main != node)
            EditorWidgets.WrappedText($"'{main.Name}' comes first in the hierarchy and is the main camera; this one is not used as the game view.");
        if (current.DataType == typeof(WaterSettings))
        {
            ImGui.TextWrapped("The node's height is the water level. Infinite water follows the camera to the horizon; Mesh draws this node's Mesh renderer as water.");
            foreach (var (preset, patch) in WaterPresets)
            {
                if (EditorWidgets.Action(preset))
                    Try(() => Mutate($"Make {MixedValues.Subject(nodes)} {preset.ToLowerInvariant()} water", () =>
                    {
                        foreach (var each in nodes) current.Set(each, patch.DeepClone().AsObject(), _assets);
                    }, nodes: nodes));
                ImGui.SameLine();
            }
            ImGui.NewLine();
            settings = card.Read(nodes) ?? settings;
        }
        if (settings["mode"]?.GetValue<string>() is { } zoneMode && current.DataType == typeof(ForceZoneSettings))
            EditorWidgets.WrappedText(zoneMode switch
            {
                nameof(ForceZoneMode.Wind) => "Accelerates along Direction by Strength in m/s².",
                nameof(ForceZoneMode.Radial) => "Accelerates away from the centre by Strength in m/s²; a negative strength attracts.",
                nameof(ForceZoneMode.Gravity) => "Replaces gravity with Strength in m/s² along Direction. 0 makes things weightless.",
                nameof(ForceZoneMode.GravityWell) => "Replaces gravity with Strength in m/s² towards the centre.",
                nameof(ForceZoneMode.Conveyor) => "Static and kinematic surfaces inside the zone carry what rests on them along Direction at Strength in m/s. The zone has to enclose the surface.",
                _ => "Slows movement and spin; Strength is the share of speed lost per second.",
            } + " Falloff scales the strength from the centre (0) to the edge (1); without keys it is full everywhere.");
        if (current.DataType == typeof(WindZoneSettings)) EditorWidgets.WrappedText(WindZoneHelp(settings["mode"]?.GetValue<string>()));
        if (current.DataType == typeof(WorldCanvasSettings)) EditorWidgets.WrappedText(WorldCanvasHelp(settings));
        if (current.DataType == typeof(CableSettings)) EditorWidgets.WrappedText(CableEditing.Help(settings));
        if (current.DataType == typeof(VirtualCameraSettings)) EditorWidgets.WrappedText(CameraEditing.Help(settings));
        if (current.DataType == typeof(CameraShakeSourceSettings))
            ImGui.TextWrapped("Shakes the cameras within Radius, in full within Inner radius. Scripts set it off with App.GetShakeSource(node).Emit().");
        if (current.DataType == typeof(PhotoModeSettings))
            ImGui.TextWrapped("Lets the player stop the game, move the camera, change the look and save pictures and videos. One node of the scene has it. Scripts reach it as App.PhotoMode.");
        if (StoryEditing.Help(current.DataType) is { } story) EditorWidgets.WrappedText(story);
        if (current.DataType == typeof(AcousticZoneSettings))
            ImGui.TextWrapped("While the listener is inside, spatial sounds echo and lose their treble. Music and flat sounds stay as they are.");
        if (current.DataType == typeof(PostVolumeSettings))
            ImGui.TextWrapped("Tick a setting to override the scene's for cameras inside. Volumes blend by Priority, the highest last; Blend distance fades a box or sphere in from outside.");
        if (current.DataType == typeof(WeatherRegionSettings))
        {
            ImGui.TextWrapped("A place with a weather of its own. Rain, snow, wet ground and lying snow follow it where they are; sky, light, fog, wind, sounds and exposure " +
                "change as the camera comes in. Regions blend by Priority, the highest last.");
            if (_editScene.Weather is null) EditorWidgets.ErrorText("The scene has no weather: enable it under Weather and electricity in the Scene page.");
        }
        if (current.DataType == typeof(ReflectionProbeSettings))
        {
            ImGui.TextWrapped("Surfaces inside reflect the surroundings of this object in place of the sky; Blend distance fades that outside. Box projection fits the picture to the room: " +
                "a Projection size of 0 uses the volume itself. Bake the pictures in the Bake panel to keep them with the scene.");
            var probes = nodes.Select(each => each.Runtime.ReflectionProbe).OfType<ReflectionProbe>().ToArray();
            if (EditorWidgets.Action("Capture again"))
                foreach (var probe in probes) probe.Capture();
        }
        if (current.DataType == typeof(FluidSettings))
            ImGui.TextWrapped("Box fills Size with liquid at rest around the node; a positive emission rate pours along local −Z. Particles outside Bounds are removed. Play mode runs the simulation.");
        if (current.DataType == typeof(DynamicLayersSettings))
            ImGui.TextWrapped("Layers blend over the mesh's material in list order, the last on top. Coverage and Pattern set where each layer starts; scripts change it in Play through App.GetDynamicLayers.");
        if (current.DataType == typeof(NavAgentSettings))
            ImGui.TextWrapped("Walks to Destination over the baked navmesh in Play mode. Bake the navmesh in the Bake panel.");
        var enabledFirst = current.Fields.OrderBy(field => field.Name == "enabled" && field.Type == typeof(bool) ? 0 : 1);
        _mixedFields = card.Mixed(nodes);
        // A field one object hides shows when another uses it.
        var others = new Lazy<JsonObject[]>(() => _mixedFields.Count == 0 ? []
            : [.. nodes.Skip(1).Select(each => current.Get(each)).OfType<object>().Distinct().Select(current.Serialize)]);
        var (unedited, wrote) = (card.Unedited, false);
        foreach (var field in enabledFirst)
        {
            if (!ShowsField(node, current, field.Name, settings)
                && !others.Value.Any(other => ShowsField(node, current, field.Name, other))) continue;
            // A field edited in this frame may have changed the ones after it.
            var before = wrote ? settings[field.Name]?.DeepClone() : unedited[field.Name];
            var mixed = _mixedFields.Contains(field.Name);
            var start = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            ImGui.PushID(field.Name);
            EditorWidgets.RowPicked = false;
            var useActive = false;
            if (mixed && field.IsList) useActive = EditorWidgets.MixedList(ComponentEditing.FieldLabel(current, field.Name), node.Name);
            else DrawCardField(nodes, current, field, settings);
            if (mixed && !field.IsList)
            {
                MarkMixedField(field.Name, field);
                useActive = !field.PerMember && (EditorWidgets.RowPicked || EnteredValue());
            }
            MarkOverride(start, nodes, $"components/{current.Section}/{field.Name}");
            DrawComponentFieldMenu(start, width, nodes, card, field, before, mixed);
            ImGui.PopID();
            if (card.Rejected is { } rejected && rejected.Field == field.Name)
            {
                EditorWidgets.OutlineInvalid();
                EditorWidgets.ErrorText(rejected.Message);
            }
            if (!JsonNode.DeepEquals(before, settings[field.Name]))
            {
                EditComponentField(nodes, card, field.Name, settings[field.Name]);
                wrote = true;
            }
            else if (useActive) EditComponentField(nodes, card, field.Name, before, whole: true);
        }
        _mixedFields = new HashSet<string>();
        if (single && current.Name == "animator") DrawAnimationPreview(node, settings);
        if (_play is not null)
        {
            if (single && current.Name == "meshRenderer") DrawTuneMaterial(node);
            ImGui.Spacing();
            return;
        }
        if (single && current.Name == "spriteAnimator") DrawSpritePreview(node);
        if (current.Name == "camera2D" && node.Components is { Camera.Projection: ProjectionMode.Perspective })
            ImGui.TextWrapped("Set the Camera's projection to Orthographic: the 2D camera follows in a flat view that looks along -Z.");
        if (current.Name == "camera" && settings["outputWidth"]!.GetValue<int>() == 0 && settings["outputHeight"]!.GetValue<int>() == 0)
            ImGui.TextWrapped("This camera draws into a region of the game window.");
        if (current.Name == "audio" && settings["clip"]?.GetValue<string>() is { } clip)
        {
            if (EditorWidgets.Action("Preview audio"))
                Try(() => PlayAudioPreview(clip, settings["gain"]!.GetValue<float>(), settings["pitch"]!.GetValue<float>()));
            if (_audioPreviewKey == clip)
            {
                ImGui.SameLine();
                if (EditorWidgets.Action("Stop preview")) StopAudioPreview();
            }
        }
        if (single && current.Name == "body") DrawColliderTools(node, ofBody: true);
        if (single && current.Name == "colliders") DrawColliderTools(node, ofBody: false);
        if (single && current.Name == "hitboxes") DrawHitboxTools(node);
        if (single && current.Name == "breakable") DrawBreakableTools(node);
        if (single && current.Name == "characterRagdoll") DrawRagdollTools(node);
        if (single && current.Name == "rigidBody2D") EditorWidgets.CheckProperty("Collider gizmo", ref _showColliderHandles);
        if (single && node.Components is { Joint2D: { BodyA: null, BodyB: null }, RigidBody2D: null } && current.Name == "joint2D")
            ImGui.TextWrapped("Choose the bodies to join. One body alone is held to the world.");
        if (single && node.Components?.ShadowCaster2D is { } caster && current.Name == "shadowCaster2D") DrawCasterTools(node, caster);
        ImGui.Spacing();
    }

    /// <summary>Whether Enter just closed the last field: a value typed over a dash counts even when it is the one the active object had.</summary>
    private static bool EnteredValue() => ImGui.IsItemDeactivated()
        && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false));

    /// <summary>Puts a dash over the last field, or over its axes that differ, when <paramref name="path"/> differs between the selected nodes.</summary>
    private void MarkMixedField(string path, ComponentField field)
    {
        if (!_mixedFields.Contains(path) || field.Members is not null) return;
        var axes = Enumerable.Range(0, 4).Count(axis => _mixedFields.Contains($"{path}.{"xyzw"[axis]}"));
        var parts = field.Type == typeof(Vector2) || field.Type == typeof(Vector2?) ? 2 : field.Type == typeof(Vector3) || field.Type == typeof(Vector3?) ? 3 : 4;
        if (!field.PerMember || axes == 0) EditorWidgets.MarkMixed();
        else EditorWidgets.MarkMixed(Enumerable.Range(0, parts).Where(axis => _mixedFields.Contains($"{path}.{"xyzw"[axis]}")).Sum(axis => 1 << axis), parts);
    }

    /// <summary>Shape and wave model of the common kinds of water, applied by the buttons on the Water card.</summary>
    private static readonly (string Label, JsonObject Patch)[] WaterPresets =
    [
        ("Ocean", new() { ["shape"] = nameof(WaterShape.Infinite), ["waves"] = nameof(WaterWaves.Ocean), ["size"] = new JsonObject { ["x"] = 64, ["y"] = 64 } }),
        ("River", new() { ["shape"] = nameof(WaterShape.Mesh), ["waves"] = nameof(WaterWaves.Flow), ["flowAlong"] = true }),
        ("Pool", new() { ["shape"] = nameof(WaterShape.Rectangle), ["waves"] = nameof(WaterWaves.Still) }),
        ("Puddle", new()
        {
            ["shape"] = nameof(WaterShape.Circle), ["waves"] = nameof(WaterWaves.Still),
            ["deepColor"] = new JsonObject { ["x"] = 0.02f, ["y"] = 0.018f, ["z"] = 0.015f },
            ["absorption"] = new JsonObject { ["x"] = 0.9f, ["y"] = 1, ["z"] = 1.2f },
            ["shoreBlend"] = 0.008f, ["wetShore"] = 0.02f, ["screenReflections"] = true, ["roughness"] = 0.03f,
        }),
    ];

    private static bool ShowsMaterialField(string name, JsonObject settings) =>
        // A custom shader draws in place of the graph.
        (name != (settings["shader"] is null ? ComponentField.ShaderParameters : "graph"))
        && (!name.StartsWith("normalUv", StringComparison.Ordinal) || settings["separateNormalUv"]?.GetValue<bool>() == true)
        && (!name.StartsWith("triplanar", StringComparison.Ordinal)
            || settings["projection"]?.GetValue<string>() is not (null or nameof(TextureProjection.Uv)));

    /// <summary>Whether the card shows <paramref name="name"/>: fields that the current mode or shape ignores stay hidden.</summary>
    internal static bool ShowsField(Node node, ComponentType type, string name, JsonObject settings)
    {
        switch (type.Name)
        {
            case "material": return ShowsMaterialField(name, settings);
            case "sprite": return SpriteEditing.Shows(name, settings);
            case "light2D" or "shadowCaster2D": return Light2DEditing.Shows(type.Name, name, settings);
            case "camera2D":
                return !(name is "referenceWidth" or "referenceHeight" or "pixelsPerUnit" or "upscale" && settings["pixelPerfect"]?.GetValue<bool>() != true
                    || name is "offset" or "deadZone" or "lookAhead" or "lookAheadLimit" or "lookAheadSmoothing" or "smoothing" && settings["targetNode"] is null
                    || name is "boundsMin" or "boundsMax" && settings["confine"]?.GetValue<bool>() != true);
            case "animator":
                // The choice of a clip is drawn once, for both ways to name it.
                return name != "clip" && !(name is "clipIndex" or "blendSpace" or "blendSpaces" or "startTime" or "loop" && settings["controller"] is not null
                    || name == "clipIndex" && settings["blendSpace"] is not null
                    || name is "rootMotionVertical" or "rootBone" && settings["rootMotion"]?.GetValue<string>() == nameof(RootMotionMode.Off)
                    || name is "rootMotionVertical" && settings["rootMotion"]?.GetValue<string>() == nameof(RootMotionMode.Character));
            case "pointLight" or "spotLight" or "areaLight":
                return name == "useProfileIntensity" ? settings["profile"]?.GetValue<string>() is { Length: > 0 }
                    : !name.StartsWith("shadow", StringComparison.Ordinal) || settings["castShadows"]?.GetValue<bool>() == true;
            case "cable": return CableEditing.Shows(name, settings);
            case "dialogue": return StoryEditing.Shows(name, settings);
            case "electricArc":
                var path = settings["mode"]?.GetValue<string>() == nameof(ElectricArcMode.Path);
                return !(path && name is "endNode" or "endOffset" or "endNodeOffset"
                    || !path && name is "pathNode" or "pathStart" or "pathEnd"
                    || name == "endOffset" && settings["endNode"] is not null
                    || name == "endNodeOffset" && settings["endNode"] is null);
            case "water":
                var waves = settings["waves"]?.GetValue<string>();
                return !(name == "size" && settings["shape"]?.GetValue<string>() == nameof(WaterShape.Mesh)
                    || name is "preset" or "windSpeed" or "windDirectionDegrees" or "followWind" && waves != nameof(WaterWaves.Ocean)
                    || name is "windSpeed" or "windDirectionDegrees" && settings["followWind"]?.GetValue<bool>() == true
                    || name is "flowAlong" && (waves != nameof(WaterWaves.Flow) || settings["shape"]?.GetValue<string>() != nameof(WaterShape.Mesh))
                    || name is "flowMap" or "flowRate" or "flowDistance" && waves != nameof(WaterWaves.Flow)
                    || name is "normalMap" or "normalTiling" or "rainRipples" or "shoreBlend" or "wetShore" or "screenReflections"
                        or "roughness" && waves == nameof(WaterWaves.Ocean)
                    || name is "density" or "linearDrag" or "angularDrag" or "currentSpeed" or "currentDirectionDegrees"
                        && settings["buoyancy"]?.GetValue<bool>() == false);
            case "worldCanvas": return ShowsWorldCanvasField(name, settings);
            case "virtualCamera": return CameraEditing.Shows(name, settings);
            case "windZone":
                var blows = settings["mode"]?.GetValue<string>();
                return !(name is "size" or "direction" && blows != nameof(WindZoneMode.Directional)
                    || name == "radius" && blows == nameof(WindZoneMode.Directional)
                    || name is "height" or "lift" or "pull" && blows != nameof(WindZoneMode.Vortex));
            case "forceZone":
                var zone = settings["shape"]?.GetValue<string>();
                var push = settings["mode"]?.GetValue<string>();
                return !(name == "size" && zone != nameof(ForceZoneShape.Box)
                    || name == "radius" && zone == nameof(ForceZoneShape.Box)
                    || name == "height" && zone != nameof(ForceZoneShape.Capsule)
                    || name == "direction" && push is nameof(ForceZoneMode.Radial) or nameof(ForceZoneMode.GravityWell) or nameof(ForceZoneMode.Drag)
                    || name == "maxSpeed" && push is not (nameof(ForceZoneMode.Wind) or nameof(ForceZoneMode.Radial))
                    || name == "affectParticles" && push == nameof(ForceZoneMode.Conveyor)
                    || name == "followWind" && push != nameof(ForceZoneMode.Wind)
                    || name == "direction" && push == nameof(ForceZoneMode.Wind) && settings["followWind"]?.GetValue<bool>() == true
                    || name == "layerMask" && settings["affectBodies"]?.GetValue<bool>() == false);
            case "springBones":
                return !(name == "groundHeight" && settings["ground"]?.GetValue<bool>() == false);
            case "audio":
                return !(name is "referenceDistance" or "maxDistance" or "rolloff" or "occlusion" && settings["spatial"]?.GetValue<bool>() == false
                    || name is "occlusionVolume" or "occlusionLowPass" or "occlusionLayers"
                        && (settings["spatial"]?.GetValue<bool>() == false || settings["occlusion"]?.GetValue<bool>() != true));
            case "acousticZone":
                var sphere = settings["shape"]?.GetValue<string>() == nameof(AcousticZoneShape.Sphere);
                return !(name == "size" && sphere || name == "radius" && !sphere);
            case "weatherRegion":
                var round = settings["shape"]?.GetValue<string>() == nameof(WeatherRegionShape.Sphere);
                return !(name == "size" && round || name == "radius" && !round);
            case "postVolume":
                var volume = settings["shape"]?.GetValue<string>();
                return !(name == "size" && volume != nameof(PostVolumeShape.Box)
                    || name == "radius" && volume != nameof(PostVolumeShape.Sphere)
                    || name == "blendDistance" && volume == nameof(PostVolumeShape.Global));
            case "reflectionProbe":
                var ball = settings["shape"]?.GetValue<string>() == nameof(ReflectionProbeShape.Sphere);
                return !(name == "size" && ball || name == "radius" && !ball
                    || name is "projectionSize" or "projectionOffset" && settings["boxProjection"]?.GetValue<bool>() == false
                    || name == "updateRate" && settings["mode"]?.GetValue<string>() != nameof(ReflectionProbeMode.Realtime));
            case "fluid":
                var emits = settings["emissionRate"]?.GetValue<float>() > 0;
                return !(name == "size" && settings["fill"]?.GetValue<string>() != nameof(FluidFill.Box)
                    || name is "emissionRadius" or "emissionSpeed" && !emits);
            case "rigidBody2D":
                return settings["motion"]?.GetValue<string>() == nameof(BodyMotion.Dynamic) || name is "motion" or "layer" or "collidesWith" or "colliders";
            case "joint2D":
                var kind = Enum.Parse<Joint2DKind>(settings["kind"]!.GetValue<string>());
                return !(name is "connectedAnchor" or "length" && kind is not (Joint2DKind.Distance or Joint2DKind.Spring)
                    || name == "axis" && kind is not (Joint2DKind.Slider or Joint2DKind.Wheel)
                    || name is "limit" or "lower" or "upper" && kind == Joint2DKind.Fixed
                    || name is "lower" or "upper" && settings["limit"]?.GetValue<bool>() != true
                    || name is "motor" or "motorSpeed" or "maxMotorForce" && kind is not (Joint2DKind.Hinge or Joint2DKind.Slider or Joint2DKind.Wheel)
                    || name is "motorSpeed" or "maxMotorForce" && settings["motor"]?.GetValue<bool>() != true
                    || name is "frequency" or "dampingRatio" && kind is not (Joint2DKind.Spring or Joint2DKind.Wheel));
            case "body":
                var shape = settings["shape"]?.GetValue<string>();
                return !(name == "boxSize" && shape != nameof(BodyShape.Box)
                    || name == "radius" && shape is not (nameof(BodyShape.Sphere) or nameof(BodyShape.Capsule))
                    || name == "height" && shape != nameof(BodyShape.Capsule)
                    || name == "decomposition" && shape != nameof(BodyShape.ConvexPieces)
                    || name is "offset" or "offsetRotation" or "isTrigger" or "surface" or "staticFriction" or "dynamicFriction" or "restitution" && shape == nameof(BodyShape.None)
                    || name == "mass" && settings["density"]?.GetValue<float>() > 0
                    || settings["motion"]?.GetValue<string>() == nameof(BodyMotion.Static) && name is "mass" or "density" or "linearDamping" or "angularDamping"
                        or "collisionDetection" or "lockedAxes" or "gravityScale" or "maxLinearVelocity" or "maxAngularVelocity" or "startAsleep"
                        or "sleepThreshold" or "solverPositionIterations" or "solverVelocityIterations" or "centerOfMassOffset" or "inertiaTensor"
                        or "buoyancyDensity");
            default:
                return true;
        }
    }

    private void DrawCardField(IReadOnlyList<Node> nodes, ComponentType type, ComponentField field, JsonObject settings)
    {
        if (type.Name == "animator" && DrawAnimatorField(nodes, type, field.Name, settings)) return;
        if (type.Name == "postVolume" && DrawPostOverride(nodes[0], type, field, settings)) return;
        if (type.Name == "weatherRegion" && field.Name == "profile")
        {
            var profile = settings["profile"]?.GetValue<string>();
            if (PickWeather("Weather profile", ref profile)) settings["profile"] = profile;
            return;
        }
        if (type.Name == "sprite" && DrawSpriteField(nodes[0], type, field, settings)) return;
        if (type.Name == "spriteRig" && DrawSpriteRigField(nodes, type, field, settings)) return;
        if (type.Name is "light2D" or "shadowCaster2D" && DrawLight2DField(nodes[0], type, field, settings)) return;
        if (type.Name == "spriteAnimator" && DrawSpriteAnimatorField(nodes[0], type, field.Name, settings)) return;
        if (type.Name == "hitboxes" && DrawHitboxesField(nodes[0], field.Name, settings)) return;
        if (type.Name == "breakable" && DrawBreakableField(field.Name, settings)) return;
        if (type.Name == "characterRagdoll" && DrawRagdollField(nodes[0], field.Name, settings)) return;
        if (type.Name == "morphTargets" && DrawMorphTargetsField(field.Name, settings)) return;
        if (type.Name == "springBones" && DrawSpringBonesField(nodes[0], field.Name, settings)) return;
        if (type.Name is "stateMachine" or "behaviourTree" && DrawLogicField(nodes[0], type, field.Name, settings)) return;
        if (type.Name is "dialogue" or "subtitles" or "cutscene" && DrawStoryField(nodes[0], type, field.Name, settings)) return;
        if (type.Name == "tilemap" && DrawTilemapField(settings, field.Name)) return;
        if (type.Name is "rigidBody2D" or "joint2D" or "character2D" && DrawPhysics2DField(type, field.Name, settings)) return;
        if (type.Name == "colliders" && field.Name == "shapes")
        {
            DrawColliders(nodes[0], settings);
            return;
        }
        if (type.Name == "body" && field.Name == "decomposition")
        {
            var decomposition = settings["decomposition"]?.Deserialize<ConvexDecompositionSettings>(Workspace.Json);
            if (DrawDecomposition(nodes[0], ref decomposition)) settings["decomposition"] = JsonSerializer.SerializeToNode(decomposition, Workspace.Json);
            return;
        }
        if (type.Name == "body" && field.Name == "layer")
        {
            var layer = settings["layer"]!.GetValue<int>();
            if (SelectLayer("Collision layer", Layers, ref layer)) settings["layer"] = layer;
            return;
        }
        if (type.Name == "body" && field.Name == "lockedAxes")
        {
            var axes = settings["lockedAxes"].Deserialize<BodyAxes>(Workspace.Json);
            var before = axes;
            DrawAxisLocks("Lock position", BodyAxes.PositionX, ref axes);
            DrawAxisLocks("Lock rotation", BodyAxes.RotationX, ref axes);
            if (axes != before) settings["lockedAxes"] = JsonSerializer.SerializeToNode(axes, Workspace.Json);
            return;
        }
        DrawComponentField(nodes[0], type, field, settings);
    }

    /// <summary>One checkbox for each of X, Y and Z on a row; <paramref name="first"/> is the X flag.</summary>
    private static void DrawAxisLocks(string label, BodyAxes first, ref BodyAxes axes)
    {
        EditorWidgets.PropertyValue(label);
        for (var axis = 0; axis < 3; axis++)
        {
            var flag = (BodyAxes)((int)first << axis);
            var on = axes.HasFlag(flag);
            if (axis > 0) ImGui.SameLine();
            if (EditorWidgets.Toggle($"{"XYZ"[axis]}##{label}", ref on)) axes ^= flag;
        }
    }

    private static EditorIcon ComponentIcon(ComponentType type) => type.Name switch
    {
        "meshRenderer" => EditorIcon.Box,
        "sprite" => EditorIcon.Image,
        "spriteAnimator" => EditorIcon.Film,
        "spriteRig" => EditorIcon.Bone,
        "camera2D" => EditorIcon.Camera,
        "tilemap" => EditorIcon.BrickWall,
        "material" => EditorIcon.Palette,
        "camera" => EditorIcon.Camera,
        "virtualCamera" => EditorIcon.Film,
        "cameraShakeSource" => EditorIcon.Zap,
        "directionalLight" => EditorIcon.Sun,
        "pointLight" => EditorIcon.Lightbulb,
        "spotLight" => EditorIcon.Spotlight,
        "areaLight" => EditorIcon.RectangleHorizontal,
        "light2D" => EditorIcon.Lightbulb,
        "shadowCaster2D" => EditorIcon.CircleDashed,
        "projector" => EditorIcon.Projector,
        "decal" => EditorIcon.Sticker,
        "mirror" => EditorIcon.MirrorRectangular,
        "worldText" => EditorIcon.Type,
        "worldCanvas" => EditorIcon.PanelsTopLeft,
        "paint" => EditorIcon.Paintbrush,
        "dynamicLayers" => EditorIcon.Layers,
        "audio" => EditorIcon.Volume2,
        "acousticZone" => EditorIcon.AudioWaveform,
        "video" => EditorIcon.Film,
        "particles" or "trail" => EditorIcon.Sparkles,
        "flame" => EditorIcon.Flame,
        "electricArc" => EditorIcon.Zap,
        "water" => EditorIcon.Waves,
        "ripple" => EditorIcon.Droplets,
        "fluid" => EditorIcon.GlassWater,
        "body" or "colliders" => EditorIcon.Atom,
        "rigidBody2D" => EditorIcon.Square,
        "joint2D" => EditorIcon.Link,
        "character2D" => EditorIcon.PersonStanding,
        "forceZone" => EditorIcon.Magnet,
        "cable" => EditorIcon.Spline,
        "windZone" => EditorIcon.Wind,
        "weatherRegion" => EditorIcon.Droplets,
        "postVolume" => EditorIcon.Eye,
        "joint" => EditorIcon.Link,
        "character" => EditorIcon.PersonStanding,
        "ragdoll" => EditorIcon.Bone,
        "vehicle" => EditorIcon.Car,
        "cloth" => EditorIcon.Shirt,
        "softBody" => EditorIcon.CircleBounce,
        "animator" => EditorIcon.Play,
        "springBones" => EditorIcon.Bone,
        "morphTargets" => EditorIcon.Smile,
        "hitboxes" => EditorIcon.PersonStanding,
        "breakable" => EditorIcon.Puzzle,
        "characterRagdoll" => EditorIcon.Bone,
        "tween" => EditorIcon.Move3d,
        "path" => EditorIcon.Spline,
        "follower" => EditorIcon.Route,
        "navAgent" => EditorIcon.Navigation,
        "widget" => EditorIcon.PanelsTopLeft,
        "saveable" => EditorIcon.Save,
        "photoMode" => EditorIcon.Camera,
        "stateMachine" => EditorIcon.CircleDot,
        "behaviourTree" => EditorIcon.GitBranch,
        "dialogue" => EditorIcon.MessageCircle,
        "subtitles" => EditorIcon.Captions,
        "cutscene" => EditorIcon.Film,
        _ => EditorIcon.Layers,
    };

    private void DrawAddComponentMenu(IReadOnlyList<Node> nodes)
    {
        ImGui.SetNextWindowSizeConstraints(new Vector2(250, 0) * Scale, new Vector2(340, 440) * Scale);
        if (!EditorWidgets.BeginPopup("Components")) return;
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        EditorWidgets.Search("##componentSearch", "Search components", ref _componentSearch, 64);
        var query = _componentSearch.Trim();
        if (query.Length == 0) DrawPasteAsNew(nodes);
        var any = false;
        foreach (var category in ComponentEditing.Categories)
        {
            var matches = ComponentEditing.MenuOrder.Where(type => ComponentEditing.Category(type) == category
                && (query.Length == 0 || type.Label.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (matches.Length == 0) continue;
            any = true;
            EditorWidgets.MenuHeading(category);
            foreach (var type in matches)
            {
                var reason = ComponentEditing.Unavailable(nodes, type, _assets);
                if (ImGui.MenuItem(EditorWidgets.Label(ComponentIcon(type), type.Label), "", false, reason is null))
                    AddComponent(nodes, type);
                if (reason is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip(reason);
            }
        }
        if (!any) ImGui.TextColored(EditorPalette.Muted, "No components match.");
        ImGui.EndPopup();
    }

    /// <summary>A component that was just added, until the inspector has scrolled to its card.</summary>
    private ComponentType? _revealComponent;

    private void ShowComponent(ComponentType type)
    {
        _componentAccordions.Set(type, true);
        _revealComponent = type;
    }

    /// <summary>Attaches <paramref name="type"/> with its defaults to every node without it, as one undo step, and opens its accordion.</summary>
    private void AddComponent(IReadOnlyList<Node> nodes, ComponentType type) => Try(() =>
    {
        var targets = ComponentEditing.Lacking(nodes, type);
        Mutate($"Add {type.Label} to {MixedValues.Subject(targets)}", () =>
        {
            foreach (var node in targets) ComponentEditing.AddDefault(node, type, _assets);
            BindEdited();
        }, nodes: targets);
        ShowComponent(type);
        Report($"{type.Label} added");
    });

    /// <summary>Writes one field of a component to every node, or leaves them as they are and flags the field.</summary>
    private void EditComponentField(IReadOnlyList<Node> nodes, ComponentCard card, string field, JsonNode? value, bool whole = false)
    {
        if (Escaped(nodes))
        {
            _cancelEdit |= card.Cancel(field);
            return;
        }
        if (_play is not null)
        {
            Try(() => Tune("change a component", () => card.Edit(nodes, field, value, _assets, history: null, whole), nodes));
            return;
        }
        var start = Stopwatch.GetTimestamp();
        try
        {
            if (card.Edit(nodes, field, value, _assets, _history, whole)) Try(() => BindEdited());
        }
        finally { RecordHistoryTime(start); }
    }

    private void DrawComponentField(Node? node, ComponentType component, ComponentField field, JsonObject settings)
    {
        var type = field.Type;
        var name = field.Name;
        var label = ComponentEditing.FieldLabel(component, name);
        var current = settings[name];
        if (type == typeof(MaterialOverrides)) DrawMaterialOverrides(node, settings, name);
        else if (type == typeof(ShaderValues)) DrawSurfaceShaderParameters(settings, instance: false);
        else if (type == typeof(UnderwaterSettings)) DrawUnderwater(node, settings, name);
        else if (type == typeof(MaterialLayers))
        {
            if (!EditorWidgets.TreeSection(EditorIcon.Layers, "Advanced material layers")) return;
            var layers = current?.AsObject() ?? JsonSerializer.SerializeToNode(MaterialLayers.Default, Workspace.Json)!.AsObject();
            foreach (var layer in ComponentField.MaterialLayerFields)
            {
                DrawComponentField(node, component, layer, layers);
                MarkMixedField($"{name}.{layer.Name}", layer);
            }
            if (current is null && layers.Deserialize<MaterialLayers>(Workspace.Json) != MaterialLayers.Default)
                settings[name] = layers;
            ImGui.TreePop();
        }
        else if (type == typeof(float))
        {
            var degrees = ComponentEditing.InDegrees(component, name);
            var value = current?.GetValue<float>() ?? 0; // A default may be left out of the file.
            if (degrees) value = float.RadiansToDegrees(value);
            if (EditorWidgets.DragFloat(label, ref value, degrees ? 0.5f : 0.02f))
                settings[name] = degrees ? float.DegreesToRadians(value) : value;
        }
        else if (type == typeof(int))
        {
            var value = current?.GetValue<int>() ?? 0;
            if (EditorWidgets.DragInt(label, ref value, 1)) settings[name] = value;
        }
        else if (type == typeof(int?))
        {
            var level = current?.GetValue<int>() ?? -1;
            if (EditorWidgets.DragInt(label, ref level, 0.05f, -1, MeshLodSettings.MaxLevels, level < 0 ? "By size" : "%d")) settings[name] = level < 0 ? null : level;
            ImGui.SetItemTooltip("The level this object is always drawn with: 0 is the full mesh. By size picks one from its height in the picture.");
        }
        else if (type == typeof(uint))
        {
            var mask = current!.GetValue<uint>();
            if (EditorWidgets.MaskCombo(label, ref mask, PhysicsLayers.Count, Layers.NameOf)) settings[name] = mask;
        }
        else if (type == typeof(uint?))
        {
            var own = current is not null;
            if (EditorWidgets.CheckProperty("Own light channels", ref own)) settings[name] = own ? node?.LayerMask ?? LightChannels.All : null;
            ImGui.SetItemTooltip("Off: the lights that share a render layer with the node light it.");
            if (current?.GetValue<uint>() is { } mask && EditorWidgets.MaskCombo(label, ref mask, PhysicsLayers.Count, Layers.NameOf)) settings[name] = mask;
        }
        else if (type == typeof(byte))
        {
            var mask = (uint)current!.GetValue<byte>();
            if (EditorWidgets.MaskCombo(label, ref mask, 8, EditorWidgets.RayGroup)) settings[name] = (byte)mask;
        }
        else if (type == typeof(bool))
        {
            var value = current?.GetValue<bool>() ?? false;
            if (EditorWidgets.CheckProperty(label, ref value)) settings[name] = value;
        }
        else if (field.IsColor && type == typeof(Vector3))
        {
            var value = current.Deserialize<Vector3>(Workspace.Json);
            if (EditorWidgets.ColorEdit3(label, ref value, ColorFlags)) settings[name] = JsonSerializer.SerializeToNode(value, Workspace.Json);
        }
        else if (field.IsColor && type == typeof(Vector4))
        {
            var value = current.Deserialize<Vector4>(Workspace.Json);
            if (EditorWidgets.ColorEdit4(label, ref value, ColorFlags)) settings[name] = JsonSerializer.SerializeToNode(value, Workspace.Json);
        }
        else if (type == typeof(Vector3))
        {
            var value = current.Deserialize<Vector3>(Workspace.Json);
            if (EditorWidgets.DragFloat3(label, ref value, 0.025f)) settings[name] = JsonSerializer.SerializeToNode(value, Workspace.Json);
        }
        else if (type == typeof(Vector3?))
        {
            var value = current.Deserialize<Vector3?>(Workspace.Json);
            var custom = value is not null;
            var plain = label.Split(" (")[0];
            if (EditorWidgets.CheckProperty($"Override {ComponentEditing.InSentence(plain)}", ref custom))
                settings[name] = custom ? JsonSerializer.SerializeToNode(name == "inertiaTensor" ? Vector3.One : Vector3.Zero, Workspace.Json) : null;
            else if (value is { } vector && EditorWidgets.DragFloat3(label, ref vector, 0.025f))
                settings[name] = JsonSerializer.SerializeToNode(vector, Workspace.Json);
        }
        else if (type == typeof(Vector2))
        {
            var value = current.Deserialize<Vector2>(Workspace.Json);
            if (EditorWidgets.DragFloat2(label, ref value, 0.025f)) settings[name] = JsonSerializer.SerializeToNode(value, Workspace.Json);
        }
        else if (type == typeof(Vector4))
        {
            var value = current.Deserialize<Vector4>(Workspace.Json);
            if (EditorWidgets.DragFloat4(label, ref value, 0.025f)) settings[name] = JsonSerializer.SerializeToNode(value, Workspace.Json);
        }
        else if (type == typeof(Quaternion))
        {
            var rotation = current.Deserialize<Quaternion>(Workspace.Json);
            if (EditorWidgets.RotationField(label + " (°)", ref rotation))
                settings[name] = JsonSerializer.SerializeToNode(rotation, Workspace.Json);
        }
        else if (type == typeof(SplinePoint[])) DrawSplinePoints(settings, name, current!.Deserialize<SplinePoint[]>(Workspace.Json)!);
        else if (type == typeof(Keyframe[]))
            DrawKeyframes(settings, name, name == "curve" ? "Easing curve" : label,
                current!.Deserialize<Keyframe[]>(Workspace.Json)!);
        else if (type == typeof(DynamicLayer[])) DrawDynamicLayers(settings, name, current!.Deserialize<DynamicLayer[]>(Workspace.Json)!);
        else if (type == typeof(string[]))
        {
            var text = string.Join('\n', current!.Deserialize<string[]>(Workspace.Json)!);
            if (EditorWidgets.InputTextMultiline(label, ref text, 4096, new Vector2(ImGui.GetContentRegionAvail().X * 0.62f, 66 * Scale)))
                settings[name] = JsonSerializer.SerializeToNode(text.Split('\n', StringSplitOptions.RemoveEmptyEntries), Workspace.Json);
        }
        else if (type.IsEnum && EditorWidgets.BeginCombo(label, ComponentEditing.FieldLabel(current!.GetValue<string>())))
        {
            foreach (var value in Enum.GetNames(type))
                if (EditorWidgets.SelectionRow($"{ComponentEditing.FieldLabel(value)}##{value}", value == current.GetValue<string>())) settings[name] = value;
            ImGui.EndCombo();
        }
        else if (type == typeof(string))
        {
            var value = current?.GetValue<string>();
            if (component.Name == "material" && name == "shader") DrawShaderPicker(label, settings);
            else if (component.Name == "meshRenderer")
            {
                if (PickAsset(label, "None", ref value, RendererChoices(name == "mesh", value))) settings[name] = value;
            }
            else if (name is "clip" or "asset" or "module")
            {
                if (PickAsset(label, "None", ref value, name == "clip" ? _audioClips : _models)) settings[name] = value;
            }
            else if (name == "profile")
            {
                if (PickAsset(label, "None", ref value, LightProfile.BuiltInKeys.Concat(_assetFiles.Where(ProjectAssets.IsLightProfile)))) settings[name] = value;
                if (value is not { Length: > 0 }) return;
                var preview = Preview(value);
                preview.Draw(96 * Scale);
                ImGui.SameLine();
                EditorWidgets.WrappedText(preview.Details);
            }
            else if (name == "surface")
            {
                if (PickSurface(ref value)) settings[name] = value;
            }
            else if (name == "bus")
            {
                if (!EditorWidgets.BeginCombo(label, MixerBuses.Contains(value) ? value! : $"{value} (missing: plays on {AudioMixer.MasterBus})")) return;
                foreach (var bus in MixerBuses)
                    if (EditorWidgets.SelectionRow(bus, bus == value)) settings[name] = bus;
                ImGui.EndCombo();
            }
            else if (name is "bodyA" or "bodyB")
            {
                var choice = _nodeLookup.Find(_editScene.Root, value)?.Name;
                if (!EditorWidgets.BeginCombo(label, choice ?? (name == "bodyA" ? "Owner or world" : "World"))) return;
                if (EditorWidgets.SelectionRow("Default", value is null)) settings[name] = null;
                foreach (var body in SceneEditing.Traverse(_editScene.Root).Where(node => node.Components?.Body is not null))
                    if (EditorWidgets.SelectionRow($"{body.Name}##{body.Id}", value == body.Id.ToString())) settings[name] = body.Id.ToString();
                ImGui.EndCombo();
            }
            else if (name is "waterNode" or "monitorNode")
            {
                bool Offered(Node other) => name == "waterNode" ? other.Components?.Water is not null : other.MeshRenderer?.Mesh is not null;
                var choice = _nodeLookup.Find(_editScene.Root, value) is { } chosen && Offered(chosen) ? chosen.Name : null;
                if (!EditorWidgets.BeginCombo(label, choice ?? (name == "waterNode" ? "Water under this node" : "None"))) return;
                if (EditorWidgets.SelectionRow(name == "waterNode" ? "Water under this node" : "None", value is null)) settings[name] = null;
                foreach (var other in SceneEditing.Traverse(_editScene.Root).Where(Offered))
                    if (EditorWidgets.SelectionRow($"{other.Name}##{other.Id}", value == other.Id.ToString())) settings[name] = other.Id.ToString();
                ImGui.EndCombo();
            }
            else if (component.Name is "electricArc" or "cable" && name is ("startNode" or "endNode" or "pathNode"))
            {
                var path = name == "pathNode";
                var fallback = path || name == "startNode" ? "This node" : "Local offset";
                var target = _nodeLookup.Find(_editScene.Root, value) ?? (value is null ? null : ElectricArcState.ResolveNode(_editScene.Root, value));
                if (!EditorWidgets.BeginCombo(label, target?.Name ?? (value is null ? fallback : $"Missing: {value}"))) return;
                if (EditorWidgets.SelectionRow(fallback, value is null)) settings[name] = null;
                foreach (var candidate in SceneEditing.Traverse(_editScene.Root))
                    if (candidate != node && (!path || candidate.Components?.Path is not null)
                        && EditorWidgets.SelectionRow($"{candidate.Name}##{candidate.Id}", candidate == target))
                        settings[name] = candidate.Id.ToString();
                ImGui.EndCombo();
            }
            else if (component.Name == "virtualCamera")
            {
                var path = name == "pathNode";
                var fallback = path ? "Between two points" : "None";
                bool Offered(Node other) => other != node && other != _editScene.Root && (!path || other.Components?.Path is not null);
                var chosen = _nodeLookup.Find(_editScene.Root, value);
                if (!EditorWidgets.BeginCombo(label, value is null ? fallback : chosen is not null && Offered(chosen) ? chosen.Name : "Missing node")) return;
                if (EditorWidgets.SelectionRow(fallback, value is null)) settings[name] = null;
                foreach (var other in SceneEditing.Traverse(_editScene.Root).Where(Offered))
                    if (EditorWidgets.SelectionRow($"{other.Name}##{other.Id}", value == other.Id.ToString())) settings[name] = other.Id.ToString();
                ImGui.EndCombo();
            }
            else if (name == "pathNode")
            {
                var target = _nodeLookup.Find(_editScene.Root, value)?.Name;
                if (!EditorWidgets.BeginCombo(label, target ?? "Choose a spline")) return;
                foreach (var path in SceneEditing.Traverse(_editScene.Root).Where(node => node.Components?.Path is not null))
                    if (EditorWidgets.SelectionRow($"{path.Name}##{path.Id}", value == path.Id.ToString())) settings[name] = path.Id.ToString();
                ImGui.EndCombo();
            }
            else if (name is "targetNode" or "subjectNode" or "actorNode")
            {
                var target = _nodeLookup.Find(_editScene.Root, value);
                if (!EditorWidgets.BeginCombo(label, target?.Name ?? (value is null ? "None" : $"Missing: {value}"))) return;
                if (EditorWidgets.SelectionRow("None", value is null)) settings[name] = null;
                foreach (var candidate in SceneEditing.Traverse(_editScene.Root).Where(other => other != node && other.Parent is not null))
                    if (EditorWidgets.SelectionRow($"{candidate.Name}##{candidate.Id}", candidate == target)) settings[name] = candidate.Id.ToString();
                ImGui.EndCombo();
            }
            else if (name is "textKey" or "tooltipKey" or "placeholderKey" or "imageKey")
            {
                var keys = _previewTexts.Keys(assets: name == "imageKey");
                if (EditorWidgets.AssetPicker(label, "None", ref value, keys, ref _assetPickerSearch, key => _previewTexts.Has(key) ? key : $"{key} (missing)",
                    _ => name == "imageKey" ? EditorIcon.Image : EditorIcon.Globe, _ => null)) settings[name] = value;
                ImGui.SetItemTooltip("A key of the string tables, which follows the language of the game. Edit the tables in the Strings panel.");
            }
            else if (name is "text" or "tooltip" or "placeholder" or "file" or "openAction")
            {
                var text = value ?? "";
                if (component.Name == "worldText" && name == "text")
                {
                    if (EditorWidgets.InputTextMultiline(label, ref text, 4096, new Vector2(-1, 70 * Scale))) settings[name] = text;
                }
                else if (EditorWidgets.InputText(label, ref text, 1024)) settings[name] = text.Length == 0 ? null : text;
            }
            else if (AssetCombo(label, component.Name == "photoMode" ? "None" : "Default", ref value, hdr: false)) settings[name] = value;
        }
    }

    private readonly NodeLookup _nodeLookup = new();

    /// <summary>What a Mesh renderer can name, listed only while its picker is open. A current value that is not in the list comes first.</summary>
    private IEnumerable<string> RendererChoices(bool mesh, string? current)
    {
        var choices = mesh ? SceneEditing.Primitives.Skip(1).Select(primitive => $"builtin:{primitive}")
            : new[] { "builtin:Default", "builtin:Ground" }.Concat(_assetFiles.Where(ProjectAssets.IsMaterial).Select(file => MaterialAssets.Prefix + file));
        if (current is not null && !choices.Contains(current)) yield return current;
        foreach (var choice in choices) yield return choice;
    }

    /// <summary>Colors are edited with a picker; HDR keeps emissive and light colors above 1 instead of clamping them.</summary>
    private const ImGuiColorEditFlags ColorFlags = ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR;

    private static bool EnumCombo<T>(string label, ref T current) where T : struct, Enum
    {
        if (!EditorWidgets.BeginCombo(label, ComponentEditing.FieldLabel(current.ToString()))) return false;
        var previous = current;
        foreach (var value in Enum.GetValues<T>())
            if (EditorWidgets.SelectionRow($"{ComponentEditing.FieldLabel(value.ToString())}##{value}", value.Equals(current))) current = value;
        ImGui.EndCombo();
        return !previous.Equals(current);
    }

    private static void DrawSplinePoints(JsonObject settings, string name, SplinePoint[] points)
    {
        if (!EditorWidgets.TreeSection(EditorIcon.Layers, $"Control points ({points.Length})")) return;
        var changed = false;
        var remove = -1;
        for (var index = 0; index < points.Length; index++)
        {
            ImGui.PushID(index);
            if (EditorWidgets.TreeSection(EditorIcon.Layers, $"Point {index + 1}"))
            {
                var (position, roll, scale, handleIn, handleOut) = points[index];
                var edited = EditorWidgets.DragFloat3("Position", ref position, 0.05f);
                var rollDegrees = float.RadiansToDegrees(roll);
                if (EditorWidgets.DragFloat("Roll (°)", ref rollDegrees, 0.5f))
                {
                    roll = float.DegreesToRadians(rollDegrees);
                    edited = true;
                }
                edited |= EditorWidgets.DragFloat("Scale", ref scale, 0.02f, 0.001f, 1000);
                edited |= EditorWidgets.DragFloat3("Incoming handle", ref handleIn, 0.025f);
                edited |= EditorWidgets.DragFloat3("Outgoing handle", ref handleOut, 0.025f);
                if (edited)
                {
                    points[index] = new SplinePoint(position, roll, scale, handleIn, handleOut);
                    changed = true;
                }
                if (points.Length > 2 && EditorWidgets.Action("Remove point", EditorTone.Danger)) remove = index;
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (remove >= 0)
        {
            points = [.. points[..remove], .. points[(remove + 1)..]];
            changed = true;
        }
        if (points.Length < 256 && EditorWidgets.Action("Add control point"))
        {
            points = [.. points, new SplinePoint(points[^1].Position + Vector3.UnitX)];
            changed = true;
        }
        if (changed) settings[name] = JsonSerializer.SerializeToNode(points, Workspace.Json);
        ImGui.TreePop();
    }
}
