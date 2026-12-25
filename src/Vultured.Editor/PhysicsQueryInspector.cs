using System.Numerics;
using System.Text.Json;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private PhysicsQuery _physicsQuery = new();
    private PhysicsQuery? _queryDraw;
    private string? _queryResult;
    private string? _queryScene;

    /// <summary>A result belongs to the scene it ran in.</summary>
    private void FollowQueryScene()
    {
        if (_queryScene == _sceneName) return;
        (_queryScene, _queryDraw, _queryResult) = (_sceneName, null, null);
        _physicsQuery = _physicsQuery with { Target = null };
    }

    private void DrawPhysicsQuery()
    {
        FollowQueryScene();
        var kind = _physicsQuery.Kind;
        var (origin, end, direction, radius, halfExtents, distance, triggers) =
            (_physicsQuery.Origin, _physicsQuery.End, _physicsQuery.Direction, _physicsQuery.Radius,
             _physicsQuery.HalfExtents, _physicsQuery.MaxDistance, _physicsQuery.IncludeTriggers);
        EnumCombo("Query", ref kind);
        EditorWidgets.DragFloat3("Query origin", ref origin, 0.05f);
        if (kind is PhysicsQueryKind.CapsuleCast or PhysicsQueryKind.OverlapCapsule)
            EditorWidgets.DragFloat3("Capsule end", ref end, 0.05f);
        if (kind is PhysicsQueryKind.SphereCast or PhysicsQueryKind.OverlapSphere or PhysicsQueryKind.CapsuleCast or PhysicsQueryKind.OverlapCapsule)
            EditorWidgets.DragFloat("Query radius", ref radius, 0.02f, 0.001f, 100000);
        if (kind is PhysicsQueryKind.BoxCast or PhysicsQueryKind.OverlapBox)
            EditorWidgets.DragFloat3("Box half-extents", ref halfExtents, 0.025f, 0.001f, 100000);
        if (kind is PhysicsQueryKind.Ray or PhysicsQueryKind.SphereCast or PhysicsQueryKind.BoxCast or PhysicsQueryKind.CapsuleCast)
        {
            EditorWidgets.DragFloat3("Query direction", ref direction, 0.02f);
            EditorWidgets.DragFloat("Max distance", ref distance, 0.05f, 0.001f, 100000);
        }
        EditorWidgets.CheckProperty("Include triggers", ref triggers);
        var target = _physicsQuery.Target;
        if (kind == PhysicsQueryKind.Closest)
        {
            var name = target is { } id ? SceneEditing.Traverse(_editScene.Root).FirstOrDefault(node => node.Id == id)?.Name : null;
            if (EditorWidgets.BeginCombo("Target collider", name ?? "Choose a collider"))
            {
                foreach (var node in SceneEditing.Traverse(_editScene.Root).Where(node => node.Components is { Body: not null } or { Path.Collision: true }))
                    if (EditorWidgets.SelectionRow($"{node.Name}##{node.Id}", target == node.Id)) target = node.Id;
                ImGui.EndCombo();
            }
        }
        _physicsQuery = _physicsQuery with
        {
            Kind = kind, Origin = origin, End = end, Direction = direction, Radius = radius, HalfExtents = halfExtents,
            MaxDistance = distance, IncludeTriggers = triggers, Target = target,
        };
        if (EditorWidgets.Action("From view camera"))
            _physicsQuery = _physicsQuery with { Origin = _viewCamera.Position, Direction = _viewCamera.Forward };
        ImGui.SameLine();
        if (EditorWidgets.Action("Run query")) Try(() =>
        {
            var result = new PhysicsQueries(_assets).Run(_editScene, _physicsQuery);
            _queryResult = JsonSerializer.Serialize(result, new JsonSerializerOptions(Workspace.Json) { WriteIndented = true });
            _queryDraw = _physicsQuery;
        });
        if (_queryResult is not { } json) return;
        ImGui.SameLine();
        if (EditorWidgets.Action("Clear")) (_queryDraw, _queryResult) = (null, null);
        EditorWidgets.WrappedText(json);
    }

    private void DrawPhysicsProbe()
    {
        FollowQueryScene();
        if (_queryDraw is not { } query) return;
        switch (query.Kind)
        {
            case PhysicsQueryKind.Ray:
            case PhysicsQueryKind.SphereCast:
            case PhysicsQueryKind.CapsuleCast:
            case PhysicsQueryKind.BoxCast:
                DebugDraw.Line(query.Origin, query.Origin + Vector3.Normalize(query.Direction) * query.MaxDistance, Accent);
                break;
        }
        switch (query.Kind)
        {
            case PhysicsQueryKind.SphereCast:
            case PhysicsQueryKind.OverlapSphere: DebugDraw.Sphere(query.Origin, query.Radius, Accent); break;
            case PhysicsQueryKind.BoxCast:
            case PhysicsQueryKind.OverlapBox: DebugDraw.Box(query.Origin, query.HalfExtents * 2, query.Rotation, Accent); break;
            case PhysicsQueryKind.CapsuleCast:
            case PhysicsQueryKind.OverlapCapsule:
                DebugDraw.Line(query.Origin, query.End, Accent);
                DebugDraw.Sphere(query.Origin, query.Radius, Accent);
                DebugDraw.Sphere(query.End, query.Radius, Accent);
                break;
            case PhysicsQueryKind.Closest: DebugDraw.Point(query.Origin, color: Accent); break;
        }
    }
}
