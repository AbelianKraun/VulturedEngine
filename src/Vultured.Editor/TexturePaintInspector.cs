using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private bool _texturePaintEnabled;
    private float _textureRadius = 12;
    private float _textureHardness = 0.65f;
    private float _textureOpacity = 0.9f;
    private Vector4 _textureColor = new(1, 0.3f, 0.1f, 1);
    private PaintBlendMode _textureBlend;
    private (Guid Node, Vector2 Uv, Vector2 Screen)? _textureSample;

    private void DrawTexturePaintControls(Node node)
    {
        if (node.Components?.Paint is not { } settings || !EditorWidgets.SectionCard(EditorIcon.Image, "Texture paint")) return;
        if (EditorWidgets.CheckProperty("Paint texture in viewport", ref _texturePaintEnabled) && _texturePaintEnabled) (_terrainPaint, _tileTool) = (false, null);
        EditorWidgets.ColorEdit4("Brush color", ref _textureColor);
        EnumCombo("Blend", ref _textureBlend);
        EditorWidgets.DragFloat("Radius in texels", ref _textureRadius, 0.25f, 1, settings.Resolution);
        EditorWidgets.DragFloat("Hardness", ref _textureHardness, 0.01f, 0, 1);
        EditorWidgets.DragFloat("Opacity", ref _textureOpacity, 0.01f, 0, 1);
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
        if (!held) _textureSample = null;
        if (!Editing || !_texturePaintEnabled || !overView || selected?.Components?.Paint is null) return false;
        var ray = _viewCamera.ScreenPointToRay(mouse, size);
        if (!_editScene.Raycast(ray, out var hit, _viewCamera.Far) || hit.Node != selected || hit.Triangle < 0)
        {
            _textureSample = null;
            return true;
        }
        draw.AddCircle(origin + mouse, Math.Clamp(_textureRadius * 0.5f, 4, 40) * Scale, Color(Accent), 24);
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
            }, mergeUndo: continuing));
            _textureSample = (selected.Id, uv, mouse);
        }
        return true;
    }
}
