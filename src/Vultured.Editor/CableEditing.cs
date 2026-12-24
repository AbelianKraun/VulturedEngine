using System.Numerics;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>What the inspector and the scene view know about the Cable component.</summary>
internal static class CableEditing
{
    /// <summary>Whether the card shows a field: what the mode or the anchors ignore stays hidden.</summary>
    public static bool Shows(string name, JsonObject settings)
    {
        var simulated = settings["mode"]?.GetValue<string>() != nameof(CableMode.Static);
        return name switch
        {
            "endOffset" => settings["endNode"] is null,
            "endNodeOffset" => settings["endNode"] is not null,
            "slack" => settings["length"]?.GetValue<float>() is null or 0,
            "layerMask" or "friction" => simulated && settings["collide"]?.GetValue<bool>() == true,
            "globalWind" => simulated && settings["windInfluence"]?.GetValue<float>() != 0,
            "massPerMeter" or "stiffness" or "bendStiffness" or "damping" or "collide" or "breakTension" or "wind" or "windInfluence" or "in2D" => simulated,
            _ => true,
        };
    }

    public static string Help(JsonObject settings) => settings["mode"]?.GetValue<string>() == nameof(CableMode.Static)
        ? "Hangs in its resting curve and follows its ends. It collides with nothing and pulls nothing. The Mesh renderer's material draws it."
        : "Shown at rest here; in Play mode it swings, collides and pulls the bodies that hold its ends. The Mesh renderer's material draws it.";

    /// <summary>The cable's settings with one end at a point of the world, on the node that holds it now.</summary>
    public static CableSettings? Move(Node node, CableEnd end, Vector3 position)
    {
        if (node.Runtime.Cable is not { } cable || !cable.Refresh() || !Matrix4x4.Invert(cable.AxesOf(end), out var inverse)) return null;
        var (settings, offset) = (cable.Settings, Vector3.Transform(position, inverse));
        return end == CableEnd.Start ? settings with { StartOffset = offset }
            : settings.EndNode is null ? settings with { EndOffset = offset } : settings with { EndNodeOffset = offset };
    }
}

internal sealed partial class EditorApp
{
    private static readonly Vector4 CableColor = new(1, 0.72f, 0.35f, 1);

    private sealed record CableDrag(Guid Node, CableEnd End, Vector3 From, Vector3 Grabbed)
    {
        public bool Changed { get; set; }
    }

    private CableDrag? _cableDrag;

    /// <summary>
    /// The two ends of a selected cable as handles that move in the plane facing the camera. Returns whether one holds the
    /// mouse, so the click does not select something else.
    /// </summary>
    private bool DrawCableHandles(Node node, ImDrawListPtr draw, Vector2 origin, Vector2 size, Vector2 mouse, bool canStart)
    {
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) || _cableDrag?.Node != node.Id) _cableDrag = null;
        if (node.Runtime.Cable is not { } cable || !cable.Refresh()) return false;
        var (start, end, holdsStart, holdsEnd) = cable.Ends();
        CableEnd? hover = null;
        foreach (var (each, at, held) in new[] { (CableEnd.End, end, holdsEnd), (CableEnd.Start, start, holdsStart) })
        {
            var spot = _viewCamera.WorldToScreenPoint(at, size);
            if (!spot.InDepthRange) continue;
            // A start at the node's origin moves with the node's own gizmo, which is there.
            var own = each == CableEnd.Start && cable.Settings is { StartNode: null } && cable.Settings.StartOffset == Vector3.Zero;
            if (canStart && !own && Vector2.Distance(spot.Position, mouse) < 9 * Scale) hover = each;
            var active = _cableDrag?.End == each || hover == each;
            draw.AddCircleFilled(origin + spot.Position, (active ? 8 : 6) * Scale, Color(held ? CableColor : CableColor with { W = 0.35f }));
            draw.AddCircle(origin + spot.Position, (active ? 8 : 6) * Scale, Color(new(0.07f, 0.10f, 0.14f, 0.95f)));
        }
        if (_cableDrag is null && hover is { } grabbed && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            var from = grabbed == CableEnd.Start ? start : end;
            if (InPlane(from) is { } touched) _cableDrag = new(node.Id, grabbed, from, touched);
        }
        if (_cableDrag is { } drag && (drag.Changed || ImGui.IsMouseDragging(ImGuiMouseButton.Left)) && InPlane(drag.From) is { } to
            && CableEditing.Move(node, drag.End, drag.From + to - drag.Grabbed) is { } moved && moved != cable.Settings)
            Try(() =>
            {
                MutateNode($"Move the {drag.End.ToString().ToLowerInvariant()} of {node.Name}", node,
                    () => node.Components = node.Components! with { Cable = moved }, mergeUndo: drag.Changed);
                drag.Changed = true;
            });
        return _cableDrag is not null || hover is not null;

        Vector3? InPlane(Vector3 point)
        {
            var ray = _viewCamera.ScreenPointToRay(mouse, size);
            var facing = Vector3.Dot(ray.Direction, _viewCamera.Forward);
            return facing > 1e-4f ? ray.Origin + ray.Direction * (Vector3.Dot(point - ray.Origin, _viewCamera.Forward) / facing) : null;
        }
    }
}
