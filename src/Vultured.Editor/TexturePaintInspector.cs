using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal static class TextureBrush
{
    /// <summary>
    /// How far a brush reaches on the surface that was hit, from the size of its triangle in the world and in the texture.
    /// Null when the triangle covers none of the texture. Where the texture is stretched to one side this is the average.
    /// </summary>
    /// <param name="radius">In the texture's own space, 1 for its whole side.</param>
    public static float? WorldRadius(in SceneHit hit, float radius)
    {
        if (hit.Triangle < 0 || hit.Node.MeshRenderer?.Mesh?.Source is not { } mesh || 3 * hit.Triangle + 2 >= mesh.Indices.Count) return null;
        var (indices, vertices, first, world) = (mesh.Indices, mesh.Vertices, 3 * hit.Triangle, hit.Node.WorldMatrix);
        var (a, b, c) = (vertices[(int)indices[first]], vertices[(int)indices[first + 1]], vertices[(int)indices[first + 2]]);
        var ground = Vector3.Cross(Vector3.TransformNormal(b.Position - a.Position, world), Vector3.TransformNormal(c.Position - a.Position, world)).Length();
        var (u, v) = (b.TexCoord - a.TexCoord, c.TexCoord - a.TexCoord);
        var image = MathF.Abs(u.X * v.Y - u.Y * v.X);
        return image > 1e-12f && ground > 0 ? radius * MathF.Sqrt(ground / image) : null;
    }
}

internal sealed partial class EditorApp
{
    private float _textureRadius = 12;
    private float _textureHardness = 0.65f;
    private float _textureOpacity = 0.9f;
    private Vector4 _textureColor = new(1, 0.3f, 0.1f, 1);
    private PaintBlendMode _textureBlend;
    private (Guid Node, Vector2 Uv, Vector2 Screen)? _textureSample;
    /// <summary>The node of the stroke under way, which goes on when the pointer leaves the surface and comes back.</summary>
    private Guid? _textureStroke;

    private void DrawTexturePaintControls(Node node)
    {
        if (node.Components?.Paint is not { } settings || !EditorWidgets.SectionCard(EditorIcon.Image, "Texture paint")) return;
        var painting = _brushes.Active == SceneBrush.Texture;
        if (EditorWidgets.CheckProperty("Paint texture in viewport", ref painting)) _brushes.Turn(SceneBrush.Texture, painting);
        EditorWidgets.ColorEdit4("Brush color", ref _textureColor);
        EnumCombo("Blend", ref _textureBlend);
        EditorWidgets.DragFloat("Radius in texels", ref _textureRadius, 0.25f, 1, settings.Resolution, flags: ImGuiSliderFlags.AlwaysClamp);
        EditorWidgets.DragFloat("Hardness", ref _textureHardness, 0.01f, 0, 1, flags: ImGuiSliderFlags.AlwaysClamp);
        EditorWidgets.DragFloat("Opacity", ref _textureOpacity, 0.01f, 0, 1, flags: ImGuiSliderFlags.AlwaysClamp);
        if (settings.Strokes is { Length: > 0 } && EditorWidgets.Action("Clear texture strokes", EditorTone.Danger))
            Try(() => MutateNode($"Clear texture strokes on {node.Name}", node, () =>
            {
                node.Components = node.Components! with { Paint = settings with { Strokes = null } };
                _graphics.ApplyTexturePaint(node);
            }));
    }

    private bool HandleTextureBrush(Node? selected, bool overView, Vector2 mouse, Vector2 size, Vector2 origin, ImDrawListPtr draw)
    {
        var held = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        if (!held) (_textureSample, _textureStroke) = (null, null);
        if (!Editing || _brushes.Active != SceneBrush.Texture || !overView || selected?.Components?.Paint is null) return false;
        var ray = _viewCamera.ScreenPointToRay(mouse, size);
        if (!_editScene.Raycast(ray, out var hit, _viewCamera.Far) || hit.Node != selected || hit.Triangle < 0)
        {
            _textureSample = null;
            return true;
        }
        var circle = TextureBrush.WorldRadius(hit, _textureRadius / selected.Components.Paint.Resolution) is { } reach
            ? Vector2.Distance(_viewCamera.WorldToScreenPoint(hit.Point, size).Position, _viewCamera.WorldToScreenPoint(hit.Point + _viewCamera.Right * reach, size).Position)
            : 8 * Scale;
        draw.AddCircle(origin + mouse, MathF.Max(circle, 2 * Scale), Color(Accent));
        var uv = Vector2.Clamp(hit.TexCoord, Vector2.Zero, Vector2.One);
        if (held && (_textureSample is not { } sample || Vector2.DistanceSquared(sample.Screen, mouse) > 4))
        {
            var continuing = _textureSample is { } previous && previous.Node == selected.Id;
            var from = continuing ? _textureSample!.Value.Uv : uv;
            var segment = continuing && Vector2.DistanceSquared(from, uv) < 0.15f;
            Try(() => MutateNode($"Paint texture on {selected.Name}", selected, () =>
            {
                TexturePainting.Append(selected, new TextureStroke(from, uv, _textureRadius, _textureHardness, _textureOpacity,
                    _textureColor, _textureBlend, segment));
                _graphics.ApplyTexturePaint(selected);
            }, mergeUndo: _textureStroke == selected.Id));
            _textureSample = (selected.Id, uv, mouse);
            _textureStroke = selected.Id;
        }
        return true;
    }
}
