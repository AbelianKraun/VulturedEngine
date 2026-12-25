using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private readonly Dictionary<LandscapeLayer, AssetPreview?> _layerPreviews = [];

    private static string[] LayerNames(LandscapeSettings settings) => [.. settings.ActiveLayers.Select((layer, index) => layer.LabelAt(index))];

    private static bool LayerCombo(string label, ref int layer, LandscapeSettings settings)
    {
        var names = LayerNames(settings);
        layer = Math.Clamp(layer, 0, names.Length - 1);
        return EditorWidgets.Combo(label, ref layer, names);
    }

    private AssetPreview? LayerPreview(LandscapeLayer layer, int index)
    {
        if (layer.Texture is { } key && layer.Tint is null) return Preview(key);
        // Only what the picture shows, so that dragging a slider does not make new ones.
        var shown = new LandscapeLayer(layer.Texture, 1, 1) { Tint = layer.Tint, Role = layer.RoleAt(index) };
        if (_layerPreviews.TryGetValue(shown, out var preview)) return preview;
        if (_layerPreviews.Count > 256) _layerPreviews.Clear();
        try { preview = AssetPreview.Layer(_assets.ReadLayer(shown, 0)); }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException) { preview = null; }
        return _layerPreviews[shown] = preview;
    }

    /// <summary>The list of layers, each with its picture and how much ground it covers, and the settings of the selected one.</summary>
    private LandscapeSettings DrawTerrainLayers(LandscapeSettings draft)
    {
        var layers = draft.ActiveLayers;
        _paintLayer = Math.Clamp(_paintLayer, 0, layers.Count - 1);
        var splat = Renderer.Terrain?.Splat is { } map && map.LayerCount == layers.Count ? map : null;
        for (var index = 0; index < layers.Count; index++)
        {
            ImGui.PushID(index);
            var coverage = splat is null ? "" : FormattableString.Invariant($"{splat.Coverage(index) * 100:0.#} %");
            var start = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            if (EditorWidgets.IconSelectionRow(EditorIcon.Mountain, layers[index].LabelAt(index), index == _paintLayer, height: 32,
                thumbnail: true, preview: LayerPreview(layers[index], index))) _paintLayer = index;
            ImGui.SetItemTooltip("Select the layer to edit and paint. The number is the share of the terrain it covers.");
            var size = ImGui.CalcTextSize(coverage);
            ImGui.GetWindowDrawList().AddText(start + new Vector2(width - size.X - 6 * Scale, (32 * Scale - size.Y) / 2),
                ImGui.GetColorU32(EditorPalette.Muted), coverage);
            ImGui.PopID();
        }

        LandscapeSettings? arranged = null;
        var selected = _paintLayer;
        if (EditorWidgets.IconButton(EditorIcon.Plus, "Add layer", layers.Count < SplatMap.MaxLayers))
        {
            arranged = draft.AddLayer(new LandscapeLayer(null, 0.25f, 0.9f));
            selected = layers.Count;
        }
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.ChevronUp, "Move layer up", selected > 0)) arranged = draft.MoveLayer(selected, --selected);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.ChevronDown, "Move layer down", _paintLayer < layers.Count - 1)) arranged = draft.MoveLayer(selected, ++selected);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Trash2, "Remove layer and its brush strokes", layers.Count > 1)) arranged = draft.RemoveLayer(selected);
        if (arranged is not null)
        {
            // The strokes move with their layers, so this is one change to the scene and not part of the draft.
            Try(() =>
            {
                new LandscapeEditing(_assets).Validate(arranged);
                SetTerrain("Arrange terrain layers", arranged);
                _terrainEdit?.Revert();
                _paintLayer = Math.Min(selected, arranged.ActiveLayers.Count - 1);
            });
            return _editScene.Landscape!;
        }

        var layer = layers[_paintLayer];
        ImGui.PushID("Layer");
        var edited = DrawTerrainLayer(layer, _paintLayer);
        ImGui.PopID();
        if (edited == layer) return draft;
        LandscapeLayer[] next = [.. layers];
        next[_paintLayer] = edited;
        return draft with { Layers = next };
    }

    private LandscapeLayer DrawTerrainLayer(LandscapeLayer layer, int index)
    {
        var name = layer.Name ?? "";
        if (CommitText("Name", ref name)) layer = layer with { Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim() };
        var (texture, tiling, roughness) = layer;
        var role = layer.RoleAt(index);
        AssetCombo("Color and height", role == TerrainLayerRole.None ? "Plain" : "Procedural", ref texture, hdr: false);
        ImGui.SetItemTooltip("A square image. Its alpha is the height that decides which layer shows through where two mix.");
        var (normal, rough, occlusion, height) = (layer.NormalMap, layer.RoughnessMap, layer.OcclusionMap, layer.HeightMap);
        AssetCombo("Normal map", "None", ref normal, hdr: false);
        AssetCombo("Roughness map", "None", ref rough, hdr: false);
        AssetCombo("Occlusion map", "None", ref occlusion, hdr: false);
        AssetCombo("Height map", "Alpha of the color", ref height, hdr: false);
        var tint = layer.Tint ?? Vector3.One;
        EditorWidgets.ColorEdit3("Tint", ref tint);
        EditorWidgets.DragFloat("Tiling per metre", ref tiling, 0.01f, 0.001f, 100);
        EditorWidgets.DragFloat("Roughness", ref roughness, 0.01f, 0, 1);
        var scale = layer.NormalScale ?? 1;
        if (normal is not null) EditorWidgets.DragFloat("Normal strength", ref scale, 0.02f, 0, 8);
        var triplanar = layer.Triplanar ?? role == TerrainLayerRole.Cliff;
        if (EditorWidgets.CheckProperty("Triplanar on slopes", ref triplanar)) layer = layer with { Triplanar = triplanar };
        ImGui.SetItemTooltip("Maps the layer from the sides too, so that it does not stretch on steep ground.");
        var chosen = (int)role;
        string[] roles = ["Only brushes", "Flat ground", "Slopes", "Cliffs", "Snow line"];
        if (EditorWidgets.Combo("Grows on", ref chosen, roles)) layer = layer with { Role = (TerrainLayerRole)chosen };
        ImGui.SetItemTooltip("Where the layer is painted by itself before the brush strokes.");
        var surface = layer.Surface;
        PickSurface(ref surface);
        return layer with
        {
            Texture = texture, Tiling = tiling, Roughness = roughness, NormalMap = normal, RoughnessMap = rough, OcclusionMap = occlusion,
            HeightMap = height, NormalScale = scale == 1 ? null : scale, Tint = tint == Vector3.One ? null : tint, Surface = surface,
        };
    }

    private void DrawTerrainBrush(LandscapeSettings current)
    {
        EditorWidgets.Section(EditorIcon.Image, "Terrain brush");
        if (EditorWidgets.CheckProperty("Paint with left mouse", ref _terrainPaint) && _terrainPaint) (_texturePaintEnabled, _tileTool) = (false, null);
        if (GroundProblem(current) is { } problem) EditorWidgets.WrappedText(problem);
        LayerCombo("Paint layer", ref _paintLayer, current);
        EditorWidgets.DragFloat("Brush radius (m)", ref _brushRadius, 0.1f, 0.01f, 1000, flags: ImGuiSliderFlags.AlwaysClamp);
        if (!_holeMode)
        {
            EditorWidgets.DragFloat("Brush strength", ref _brushStrength, 0.01f, 0, 1, flags: ImGuiSliderFlags.AlwaysClamp);
            EditorWidgets.DragFloat("Brush falloff", ref _brushFalloff, 0.01f, 0, 1, flags: ImGuiSliderFlags.AlwaysClamp);
        }
        if (EditorWidgets.CheckProperty("Cut holes", ref _holeMode) && _holeMode) (_scatterMode, _sculptMode) = (false, false);
        if (!_holeMode && current.Holes is null) return;
        if (_holeMode)
        {
            EditorWidgets.CheckProperty("Square hole", ref _squareHole);
            ImGui.TextWrapped("Cut with left mouse. Hold Ctrl to fill.");
        }
        if (Renderer.Terrain?.Heightfield.Holes is { Count: > 0 } holes)
        {
            EditorWidgets.EmptyState(FormattableString.Invariant($"{holes.Count} cells cut, {holes.Count * holes.CellSize * holes.CellSize:0.#} m²"));
            if (EditorWidgets.Action("Fill every hole")) Try(() => SetTerrain("Fill every hole", current with { Holes = null }));
        }
    }

    private void StrokeHole(LandscapeSettings settings, Vector2 point)
    {
        var hole = new LandscapeHole(point, _brushRadius, ImGui.GetIO().KeyCtrl, _squareHole);
        Try(() => MutateSettings(hole.Fill ? "Fill terrain hole" : "Cut terrain hole", () =>
        {
            LandscapeEditing.CheckHole(hole);
            _editScene.Landscape = settings with { Holes = [.. settings.Holes ?? [], hole] };
            _graphics.ApplyTerrain(_editScene);
        }, mergeUndo: _lastPaint is not null));
        _lastPaint = point;
    }
}
