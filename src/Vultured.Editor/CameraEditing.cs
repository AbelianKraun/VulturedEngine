using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Animation;

namespace Vultured.Editor;

/// <summary>Checks, fields and gizmos of the Virtual camera component, and the scene's Cameras settings.</summary>
internal static class CameraEditing
{
    public static void Check(Node node, VirtualCameraSettings settings)
    {
        settings.Validate();
        if (node.Components?.Camera is not null) throw new ArgumentException("Put the Virtual camera on its own node: it drives the node with the main Camera.");
        var current = node.Components?.VirtualCamera;
        Target(settings.FollowNode, current?.FollowNode, "follow", null);
        Target(settings.LookAtNode, current?.LookAtNode, "look at", null);
        Target(settings.PathNode, current?.PathNode, "ride", other => other.Components?.Path is not null);

        // A target that was deleted since must not stand in the way of the other settings.
        void Target(string? id, string? before, string verb, Func<Node, bool>? fits)
        {
            if (id is null || id == before) return;
            if (ComponentEditing.FindReference(node, id) is not { } other || fits?.Invoke(other) == false)
                throw new ArgumentException(fits is null ? $"Choose a node of this scene to {verb}." : "Choose a node with a Spline path, or none for the two dolly points.");
            for (var above = other; above is not null; above = above.Parent)
                if (above == node) throw new ArgumentException($"A camera cannot {verb} itself or a node under it.");
        }
    }

    /// <summary>Hides what the body and the targets leave unused.</summary>
    public static bool Shows(string name, JsonObject settings)
    {
        var orthographic = settings["projection"]?.GetValue<string>() == nameof(ProjectionMode.Orthographic);
        var body = Enum.Parse<VirtualCameraBody>(settings["body"]!.GetValue<string>());
        var follows = body is VirtualCameraBody.Follow or VirtualCameraBody.ThirdPerson or VirtualCameraBody.FirstPerson;
        var nearest = settings["dollyToTarget"]?.GetValue<bool>() == true;
        var aims = settings["lookAtNode"] is not null;
        return name switch
        {
            "fieldOfView" => !orthographic,
            "orthographicSize" => orthographic,
            "followNode" => follows || body == VirtualCameraBody.Dolly && nearest,
            "followOffset" or "space" => follows,
            "damping" => body is VirtualCameraBody.Follow or VirtualCameraBody.ThirdPerson or VirtualCameraBody.Dolly,
            "headingDamping" => follows && settings["space"]?.GetValue<string>() == nameof(VirtualCameraSpace.TargetHeading),
            "yaw" or "pitch" => body is VirtualCameraBody.ThirdPerson or VirtualCameraBody.FirstPerson,
            "distance" or "shoulder" or "collisionRadius" => body == VirtualCameraBody.ThirdPerson,
            "collisionLayers" or "collisionReturn" => body == VirtualCameraBody.ThirdPerson && settings["collisionRadius"]!.GetValue<float>() > 0,
            "pathNode" or "dollyToTarget" => body == VirtualCameraBody.Dolly,
            "dollyStart" or "dollyEnd" => body == VirtualCameraBody.Dolly && settings["pathNode"] is null,
            "dollyPosition" or "dollySpeed" => body == VirtualCameraBody.Dolly && !nearest,
            "lookAtOffset" or "screenPosition" or "deadZone" or "softZone" or "aimDamping" => aims,
            _ => true,
        };
    }

    public static string Help(JsonObject settings) => Enum.Parse<VirtualCameraBody>(settings["body"]!.GetValue<string>()) switch
    {
        VirtualCameraBody.Fixed => "Stands at its node.",
        VirtualCameraBody.Follow => "Keeps Follow offset from the follow node.",
        VirtualCameraBody.ThirdPerson => "Orbits a pivot at Follow offset from the follow node and stays in front of walls. Scripts turn it with App.GetVirtualCamera(node).Orbit.",
        VirtualCameraBody.FirstPerson => "Looks out from Follow offset on the follow node. Scripts turn it with App.GetVirtualCamera(node).Orbit.",
        _ => "Rides a Spline path, or the line between two points in the parent's space.",
    } + " In Play the enabled virtual camera with the highest priority drives the main camera; Scene → Cameras sets the blends.";

    /// <summary>
    /// Merges a JSON patch into the scene's camera settings. A list of blends replaces the old one.
    /// </summary>
    public static CameraDirectorSettings Patch(Scene scene, JsonObject patch)
    {
        var merged = JsonSerializer.SerializeToNode(scene.Cameras.Settings, Workspace.Json)!.AsObject();
        foreach (var (key, value) in patch)
        {
            if (!merged.ContainsKey(key)) throw new ArgumentException($"Unknown camera setting '{key}'. Use {string.Join(", ", merged.Select(pair => pair.Key))}.");
            merged[key] = value?.DeepClone();
        }
        return Set(scene, merged.Deserialize<CameraDirectorSettings>(Workspace.Json)!);
    }

    public static CameraDirectorSettings Set(Scene scene, CameraDirectorSettings settings)
    {
        settings.Validate();
        // A rule whose camera was deleted since stays, to work again when the deletion is undone.
        foreach (var id in Named(settings).Except(Named(scene.Cameras.Settings)))
            if (ComponentEditing.FindReference(scene.Root, id)?.Components?.VirtualCamera is null)
                throw new ArgumentException($"Node {id} has no Virtual camera.");
        return scene.Cameras.Settings = settings;

        static IEnumerable<string> Named(CameraDirectorSettings settings) =>
            settings.Blends.SelectMany(blend => new[] { blend.FromNode, blend.ToNode }).OfType<string>();
    }

    private static readonly Vector4 ShotColor = new(0.45f, 0.95f, 0.85f, 0.9f);
    private static readonly Vector4 DeadColor = new(0.45f, 0.95f, 0.5f, 0.9f);
    private static readonly Vector4 SoftColor = new(0.4f, 0.6f, 1, 0.8f);
    private static readonly Vector4 RigColor = new(1, 0.8f, 0.35f, 0.8f);

    /// <summary>
    /// The shot a virtual camera gives while nothing moves: its lens; and when it is selected also its rig, its track, and
    /// the dead (green) and soft (blue) zones at the distance of the target.
    /// </summary>
    /// <returns>Where the camera stands, or null when its settings make no shot.</returns>
    public static Vector3? Draw(Node node, float aspect, bool selected)
    {
        if (node.Runtime.VirtualCamera is not { } camera || camera.Preview(aspect) is not { } pose) return null;
        var settings = node.Components!.VirtualCamera!;
        var color = selected ? ShotColor : ShotColor with { W = 0.4f };
        var height = settings.Projection == ProjectionMode.Orthographic ? settings.OrthographicSize : MathF.Tan(settings.FieldOfView * 0.5f);
        var half = new Vector2(height * aspect, height);

        Vector3 On(Vector2 screen, float depth)
        {
            var flat = new Vector2((screen.X - 0.5f) * 2 * half.X, (0.5f - screen.Y) * 2 * half.Y) * (settings.Projection == ProjectionMode.Orthographic ? 1 : depth);
            return pose.Position + Vector3.Transform(new Vector3(flat, -depth), pose.Rotation);
        }

        void Zone(Vector2 min, Vector2 max, float depth, Vector4 ink)
        {
            Vector3 a = On(min, depth), b = On(new(max.X, min.Y), depth), c = On(max, depth), d = On(new(min.X, max.Y), depth);
            DebugDraw.Line(a, b, ink);
            DebugDraw.Line(b, c, ink);
            DebugDraw.Line(c, d, ink);
            DebugDraw.Line(d, a, ink);
        }

        const float reach = 1.5f;
        Zone(Vector2.Zero, Vector2.One, reach, color);
        foreach (var corner in new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY, Vector2.One }) DebugDraw.Line(On(corner, 0), On(corner, reach), color);
        if (!selected) return pose.Position;

        if (camera.LookAt is { } subject)
        {
            var point = subject.WorldMatrix.Translation + settings.LookAtOffset;
            var depth = MathF.Max(Vector3.Dot(point - pose.Position, pose.Forward), settings.Near);
            Zone(settings.ScreenPosition - settings.DeadZone * 0.5f, settings.ScreenPosition + settings.DeadZone * 0.5f, depth, DeadColor);
            Zone(settings.ScreenPosition - settings.SoftZone * 0.5f, settings.ScreenPosition + settings.SoftZone * 0.5f, depth, SoftColor);
            DebugDraw.Line(pose.Position, point, DeadColor with { W = 0.4f });
        }
        if (settings.Body == VirtualCameraBody.Dolly) Track(camera.Track());
        else if (settings.Body != VirtualCameraBody.Fixed && camera.Follow is { } target)
        {
            var origin = target.WorldMatrix.Translation;
            var space = settings.Space == VirtualCameraSpace.World ? Quaternion.Identity
                : Camera.Orientation(CameraAim.YawOf(LightGather.Forward(target.WorldMatrix)), 0);
            var pivot = settings.Body == VirtualCameraBody.ThirdPerson ? origin + Vector3.Transform(settings.FollowOffset, space) : origin;
            DebugDraw.Line(origin, pivot, RigColor);
            DebugDraw.Line(pivot, pose.Position, RigColor);
            if (settings.Body == VirtualCameraBody.ThirdPerson)
            {
                // The circle it runs round on when only the yaw changes.
                var level = pivot with { Y = pose.Position.Y };
                DebugDraw.Circle(level, Vector3.UnitY, Vector3.Distance(level, pose.Position), RigColor);
                if (settings.CollisionRadius > 0) DebugDraw.Sphere(pose.Position, settings.CollisionRadius, RigColor);
            }
        }
        return pose.Position;

        static void Track((Vultured.Splines.Spline Curve, Matrix4x4 World) rail)
        {
            var length = rail.Curve.Length;
            if (length < 1e-5f) return;
            var steps = Math.Clamp((int)(length * 4), 1, 200);
            var from = Vector3.Transform(rail.Curve.GetPositionAtDistance(0), rail.World);
            for (var step = 1; step <= steps; step++)
            {
                var to = Vector3.Transform(rail.Curve.GetPositionAtDistance(length * step / steps), rail.World);
                DebugDraw.Line(from, to, RigColor);
                from = to;
            }
        }
    }
}

internal sealed partial class EditorTools
{
    private Operation[] CameraTools() =>
    [
        Change("cameras_set", "Change how the scene's virtual cameras blend and how camera shakes look. Virtual cameras themselves are virtualCamera components.",
            (scene, args) => CameraEditing.Patch(scene, args.GetProperty("settings").Deserialize<JsonObject>() ?? throw new ArgumentException("Expected an object.")),
            [new Parameter("settings", "object", "Any of blendSeconds, blendEase, blends ([{fromNode, toNode, seconds, ease}], where a missing node stands for any camera), "
                + "shakeOffset in metres, shakeAngle in radians and shakeFrequency.", true)]),
    ];
}

internal sealed partial class EditorApp
{
    private void DrawCamerasInspector()
    {
        var cameras = _editScene.Cameras.Settings;
        ImGuiNET.ImGui.TextWrapped("In Play the enabled Virtual camera with the highest priority drives the main camera.");
        var seconds = cameras.BlendSeconds;
        DragEdit("camera blend time", EditorWidgets.DragFloat("Blend (s)", ref seconds, 0.02f, 0, 60), () => Set(cameras with { BlendSeconds = seconds }));
        var ease = cameras.BlendEase;
        if (EnumCombo("Blend curve", ref ease)) Change("Change camera blend curve", cameras with { BlendEase = ease });

        var shots = SceneEditing.Traverse(_editScene.Root).Where(node => node.Components?.VirtualCamera is not null).ToArray();
        for (var index = 0; index < cameras.Blends.Length; index++)
        {
            ImGuiNET.ImGui.PushID(index);
            var (row, blend) = (index, cameras.Blends[index]);
            if (EditorWidgets.TreeSection(EditorIcon.Camera, $"{Name(blend.FromNode)} to {Name(blend.ToNode)}###blend"))
            {
                var (from, to) = (blend.FromNode, blend.ToNode);
                if (Pick("From", ref from)) Change("Change camera blend", With(blend with { FromNode = from }));
                if (Pick("To", ref to)) Change("Change camera blend", With(blend with { ToNode = to }));
                var time = blend.Seconds;
                DragEdit($"camera blend {row}", EditorWidgets.DragFloat("Seconds (0 cuts)", ref time, 0.02f, 0, 60), () => Set(With(blend with { Seconds = time })));
                var curve = blend.Ease;
                if (EnumCombo("Curve", ref curve)) Change("Change camera blend", With(blend with { Ease = curve }));
                if (EditorWidgets.Action("Remove blend", EditorTone.Danger))
                    Change("Remove camera blend", cameras with { Blends = [.. cameras.Blends[..row], .. cameras.Blends[(row + 1)..]] });
                ImGuiNET.ImGui.TreePop();
            }
            ImGuiNET.ImGui.PopID();

            CameraDirectorSettings With(CameraBlend changed)
            {
                CameraBlend[] blends = [.. cameras.Blends];
                blends[row] = changed;
                return cameras with { Blends = blends };
            }
        }
        if (EditorWidgets.Action("Add blend"))
            Change("Add camera blend", cameras with { Blends = [.. cameras.Blends, new() { Seconds = cameras.BlendSeconds, Ease = cameras.BlendEase }] });

        var offset = cameras.ShakeOffset;
        DragEdit("camera shake offset", EditorWidgets.DragFloat("Shake offset (m)", ref offset, 0.005f, 0, 10), () => Set(cameras with { ShakeOffset = offset }));
        var angle = float.RadiansToDegrees(cameras.ShakeAngle);
        DragEdit("camera shake angle", EditorWidgets.DragFloat("Shake angle (°)", ref angle, 0.05f, 0, 90),
            () => Set(cameras with { ShakeAngle = float.DegreesToRadians(angle) }));
        var frequency = cameras.ShakeFrequency;
        DragEdit("camera shake frequency", EditorWidgets.DragFloat("Shake frequency (1/s)", ref frequency, 0.1f, 0, 100), () => Set(cameras with { ShakeFrequency = frequency }));

        void Set(CameraDirectorSettings next) => CameraEditing.Set(_editScene, next);
        void Change(string name, CameraDirectorSettings next) => Try(() => MutateSettings(name, () => Set(next)));
        string Name(string? id) => id is null ? "Any camera" : shots.FirstOrDefault(shot => shot.Id.ToString() == id)?.Name ?? "Missing camera";

        bool Pick(string label, ref string? id)
        {
            if (!EditorWidgets.BeginCombo(label, Name(id))) return false;
            var before = id;
            if (EditorWidgets.SelectionRow("Any camera", id is null)) id = null;
            foreach (var shot in shots)
                if (EditorWidgets.SelectionRow($"{shot.Name}##{shot.Id}", id == shot.Id.ToString())) id = shot.Id.ToString();
            ImGuiNET.ImGui.EndCombo();
            return id != before;
        }
    }
}
