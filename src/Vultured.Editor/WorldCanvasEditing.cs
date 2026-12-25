using System.Numerics;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private static readonly Vector4 CanvasColor = new(0.55f, 0.72f, 1, 0.85f);

    private readonly SceneNodeList _canvasNodes = new(node => node.Components is { WorldCanvas: not null } or { Widget: not null });
    private Scene? _canvasPreviewScene;
    private (Node Node, NodeComponents Components, Texture? Image, Texture? Skin, int Texts)[] _canvasPreview = [];

    /// <summary>Shows the World canvases of the scene being edited with their Widget components, which only look and take no input.</summary>
    /// <param name="scene">Null while the game plays, which has canvases of its own.</param>
    private void UpdateCanvasPreview(Scene? scene)
    {
        if (_canvasPreviewScene != scene)
        {
            if (_canvasPreviewScene is { } previous) WorldUi.Remove(previous);
            if (scene is not null) WorldUi.Add(scene, null);
            (_canvasPreviewScene, _canvasPreview) = (scene, []);
        }
        if (scene is null) return;

        var parts = _canvasNodes.Of(scene, SceneVersion).Where(node => node.VisibleInHierarchy)
            .Select(node => (Node: node, Components: node.Components!, Image: Resolve(node.Components!.Widget?.Image), Skin: Resolve(node.Components!.Widget?.Skin),
                Texts: node.Components!.Widget?.HasKeys == true ? _previewTextsVersion : 0)).ToArray();
        if (parts.SequenceEqual(_canvasPreview)) return;
        _canvasPreview = parts;
        foreach (var canvas in WorldUi.Canvases)
        {
            canvas.Show(null);
            canvas.Refresh();
        }
        var widgets = new Dictionary<Node, Ui.Widget>();
        foreach (var (node, components, _, _, _) in parts)
            if (components.Widget is { } settings) SceneWidgets.Attach(node, SceneWidgets.Create(node, settings, Resolve, texts: _previewTexts), null, widgets);

        Texture? Resolve(string? key) => key is null ? null : _graphics.ResolveTexture(key);
    }

    /// <summary>The edge of a World canvas's quad and, on a selected one, how far away it can be used.</summary>
    private static void WorldCanvasOutline(WorldCanvas canvas, Matrix4x4 world, bool selected)
    {
        var color = selected ? CanvasColor : CanvasColor with { W = 0.45f };
        var settings = canvas.Settings;
        if (canvas.Quad?.Source is { } quad)
        {
            // Its vertices are pairs from the left to the right, the upper one first.
            var points = quad.Vertices.Select(vertex => Vector3.Transform(vertex.Position, world)).ToArray();
            DebugDraw.Line(points[0], points[1], color);
            DebugDraw.Line(points[^2], points[^1], color);
            for (var index = 2; index < points.Length; index++) DebugDraw.Line(points[index - 2], points[index], color);
        }
        if (!selected || !settings.Interactive || settings.Surface != WorldCanvasSurface.Quad) return;
        var (centre, front) = (world.Translation, Vector3.TransformNormal(Vector3.UnitZ, world));
        if (!(front.Length() > 1e-6f)) return;
        front = Vector3.Normalize(front);
        var end = centre + front * settings.Reach;
        var side = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, world)) * 0.1f;
        DebugDraw.Line(centre, end, color);
        DebugDraw.Line(end - side, end + side, color);
    }

    private static string WorldCanvasHelp(JsonObject settings) =>
        (settings["surface"]?.GetValue<string>() == nameof(WorldCanvasSurface.Mesh)
            ? "Draws a game GUI on the node's mesh: its UVs from 0 to 1 span the canvas."
            : "Draws a game GUI on a rectangle that faces the node's +Z axis.")
        + " UI widgets on the nodes below go on it, and scripts fill App.GetWorldCanvas(node).Gui.";

    private static bool ShowsWorldCanvasField(string name, JsonObject settings) =>
        !(name is "width" or "height" or "curvature" && settings["surface"]?.GetValue<string>() == nameof(WorldCanvasSurface.Mesh)
            || name == "brightness" && settings["shading"]?.GetValue<string>() == nameof(WorldCanvasShading.Lit)
            || name is "reach" or "blockedBy" or "pressAction" or "lockOnPress" or "showPointer" && settings["interactive"]?.GetValue<bool>() == false);
}
