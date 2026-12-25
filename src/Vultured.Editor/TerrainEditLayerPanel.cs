using System.Numerics;
using ImGuiNET;
using Vultured.Splines;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    /// <summary>The selected edit layer, or null for the base.</summary>
    private Guid? _editLayer;

    /// <summary>The edit layer that brushes work on, or null for the base.</summary>
    private Guid? ActiveEditLayer(LandscapeSettings? settings) =>
        _editLayer is { } id && TerrainEditLayers.IndexOf(settings?.EditLayers, id) >= 0 ? id : null;

    private static EditorIcon IconOf(TerrainLayerKind kind) => kind switch
    {
        TerrainLayerKind.Noise => EditorIcon.Sparkles, TerrainLayerKind.Stamp => EditorIcon.Image,
        TerrainLayerKind.Road => EditorIcon.Route, TerrainLayerKind.River => EditorIcon.Waves, _ => EditorIcon.Layers,
    };

    /// <summary>The stack of edits, the last on top as it lies over the others, and the settings of the selected one.</summary>
    private void DrawEditLayers(LandscapeSettings current)
    {
        EditorWidgets.Section(EditorIcon.Layers, "Edit layers");
        var layers = current.EditLayers ?? [];
        var selected = ActiveEditLayer(current);
        for (var index = layers.Length - 1; index >= 0; index--)
        {
            var row = layers[index];
            ImGui.PushID(row.Id.ToString());
            if (EditorWidgets.IconButton(row.Enabled ? EditorIcon.Eye : EditorIcon.EyeOff, row.Enabled ? "Turn the layer off" : "Turn the layer on"))
                ChangeLayers(row.Enabled ? "Turn off terrain layer" : "Turn on terrain layer", TerrainEditLayers.Set(layers, row with { Enabled = !row.Enabled }));
            ImGui.SameLine();
            var label = row.Opacity < 1 ? FormattableString.Invariant($"{row.Name}   {row.Opacity * 100:0} %") : row.Name;
            if (EditorWidgets.IconSelectionRow(IconOf(row.Kind), label, selected == row.Id)) _editLayer = row.Id;
            ImGui.PopID();
        }
        if (EditorWidgets.IconSelectionRow(EditorIcon.Mountain, "Base", selected is null)) _editLayer = null;
        ImGui.SetItemTooltip("The terrain's own ground with what was sculpted and painted on it. Brushes work on the selected row.");

        if (EditorWidgets.IconButton(EditorIcon.Plus, "Add edit layer", layers.Length < TerrainEditLayers.Most)) ImGui.OpenPopup("Add edit layer");
        if (EditorWidgets.BeginPopup("Add edit layer"))
        {
            foreach (var kind in Enum.GetValues<TerrainLayerKind>())
                if (EditorWidgets.IconSelectionRow(IconOf(kind), kind == TerrainLayerKind.Sculpt ? "Sculpt and paint" : kind.ToString()))
                {
                    AddEditLayer(kind);
                    ImGui.CloseCurrentPopup();
                }
            ImGui.EndPopup();
        }
        var place = selected is { } active ? TerrainEditLayers.IndexOf(layers, active) : -1;
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.ChevronUp, "Move edit layer up", place >= 0 && place < layers.Length - 1))
            ChangeLayers("Move terrain layer", TerrainEditLayers.Move(layers, layers[place].Id, place + 1));
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.ChevronDown, "Move edit layer down", place > 0))
            ChangeLayers("Move terrain layer", TerrainEditLayers.Move(layers, layers[place].Id, place - 1));
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Trash2, "Remove edit layer", place >= 0))
        {
            ChangeLayers("Remove terrain layer", TerrainEditLayers.Remove(layers, layers[place].Id));
            return;
        }
        if (place < 0) return;
        var layer = layers[place];
        ImGui.PushID(layer.Id.ToString());
        var edited = DrawEditLayer(layer, current);
        ImGui.PopID();
        if (edited != layer && ReferenceEquals(_editScene.Landscape, current))
            ChangeLayers("Edit terrain layer", TerrainEditLayers.Set(layers, edited), merge: _editLayerDrag, change: (layer, edited));
        _editLayerDrag = ImGui.IsAnyItemActive() && (_editLayerDrag || edited != layer);
    }

    private bool _editLayerDrag;

    /// <param name="change">The one layer that is another now, when the rest of the stack is as it was. A drag changes it in every frame, so nothing else is checked then.</param>
    private void ChangeLayers(string name, TerrainEditLayer[]? layers, bool merge = false, (TerrainEditLayer Before, TerrainEditLayer After)? change = null) => Try(() => MutateSettings(name, () =>
    {
        var next = _editScene.Landscape! with { EditLayers = layers };
        var editing = new LandscapeEditing(_assets);
        if (change is { } one) editing.ValidateEditLayer(one.After, next.ActiveLayers.Count, one.Before);
        else editing.Validate(next);
        _editScene.Landscape = next;
        _graphics.ApplyTerrain(_editScene);
    }, mergeUndo: merge));

    private void AddEditLayer(TerrainLayerKind kind)
    {
        var layers = _editScene.Landscape!.EditLayers;
        var name = $"{(kind == TerrainLayerKind.Sculpt ? "Layer" : kind)} {(layers?.Length ?? 0) + 1}";
        var middle = new Vector2(_viewPivot.X, _viewPivot.Z);
        if (kind is TerrainLayerKind.Road or TerrainLayerKind.River)
        {
            AddTerrainPath(kind == TerrainLayerKind.Road ? TerrainSplineKind.Road : TerrainSplineKind.River, name, middle);
            return;
        }
        var layer = new TerrainEditLayer { Name = name };
        if (kind == TerrainLayerKind.Noise) layer = layer with { Noise = new() };
        if (kind == TerrainLayerKind.Stamp) Try(() =>
        {
            layer = layer with { Stamp = new(_stampImage ?? throw new InvalidOperationException("Choose a stamp image under Sculpt the ground first.")) { Center = middle } };
            Add();
        });
        else Add();

        void Add()
        {
            ChangeLayers("Add terrain layer", TerrainEditLayers.Add(layers, layer));
            _editLayer = layer.Id;
        }
    }

    /// <summary>A path of four points across the middle of the view, for its handles to be dragged from there.</summary>
    private void AddTerrainPath(TerrainSplineKind kind, string name, Vector2 middle)
    {
        if (Renderer.Terrain?.Heightfield is not { } field) return;
        Try(() => Mutate($"Add {name}", () =>
        {
            var half = field.WorldSize * 0.5f;
            var low = field.Origin;
            var right = Vector3.Cross(_viewCamera.Forward, Vector3.UnitY);
            var along = right.LengthSquared() > 1e-6f ? Vector2.Normalize(new(right.X, right.Z)) : Vector2.UnitX;
            var reach = MathF.Min(field.WorldSize * 0.2f, 40);
            middle = Vector2.Clamp(middle, low + new Vector2(half * 0.4f), low + new Vector2(half * 1.6f));
            var (node, layer) = TerrainPathEditing.Create(_editScene, kind, name,
                TerrainPathEditing.Drape(field, Enumerable.Range(0, 4).Select(i => middle + along * reach * (i / 1.5f - 1)), kind), kind == TerrainSplineKind.Road ? 6 : 8, 1.5f, material: null);
            _graphics.Bind(_editScene);
            _graphics.ApplyTerrain(_editScene);
            _editLayer = layer.Id;
            _splinePoint = 1;
            _selection.Replace(node.Id);
        }));
    }

    private TerrainEditLayer DrawEditLayer(TerrainEditLayer layer, LandscapeSettings settings)
    {
        var (name, opacity, blend) = (layer.Name, layer.Opacity, layer.Blend);
        if (CommitText("Name", ref name) && !string.IsNullOrWhiteSpace(name)) layer = layer with { Name = name.Trim() };
        EditorWidgets.DragFloat("Opacity", ref opacity, 0.01f, 0, 1, flags: ImGuiSliderFlags.AlwaysClamp);
        EnumCombo("Blend", ref blend);
        ImGui.SetItemTooltip("Add raises and lowers what lies below. Max only lifts it, Min only cuts it, and Replace takes this layer's height.");
        layer = layer with { Opacity = opacity, Blend = blend };
        if (layer.Noise is { } noise)
        {
            var (amount, scale, seed, level, center, whole, radius, falloff) = (noise.Amount, noise.Scale, noise.Seed, noise.Level, noise.Center, noise.Radius is null, noise.Radius ?? 50, noise.Falloff);
            EditorWidgets.DragFloat("Amount (m)", ref amount, 0.05f, -10000, 10000, flags: ImGuiSliderFlags.AlwaysClamp);
            EditorWidgets.DragFloat("Hill distance (m)", ref scale, 0.1f, 0.01f, 100000, flags: ImGuiSliderFlags.AlwaysClamp);
            EditorWidgets.InputInt("Seed", ref seed);
            if (blend != TerrainLayerBlend.Add) EditorWidgets.DragFloat("Level (m)", ref level, 0.1f, -100000, 100000, flags: ImGuiSliderFlags.AlwaysClamp);
            EditorWidgets.CheckProperty("Whole terrain", ref whole);
            if (!whole)
            {
                EditorWidgets.DragFloat2("Center (X, Z)", ref center, 0.2f);
                center = Vector2.Clamp(center, new(-100000), new(100000));
                EditorWidgets.DragFloat("Radius (m)", ref radius, 0.2f, 0.01f, 100000, flags: ImGuiSliderFlags.AlwaysClamp);
                EditorWidgets.DragFloat("Falloff", ref falloff, 0.01f, 0, 1, flags: ImGuiSliderFlags.AlwaysClamp);
            }
            return layer with { Noise = noise with { Amount = amount, Scale = scale, Seed = seed, Level = level, Center = center, Radius = whole ? null : radius, Falloff = falloff } };
        }
        if (layer.Stamp is { } stamp)
        {
            var image = stamp.Image;
            var (center, size, height, rotation, falloff, level) = (stamp.Center, stamp.Size, stamp.Height, stamp.RotationDegrees, stamp.Falloff, stamp.Level);
            PickAsset("Image", null, ref image!, _assetFiles.Where(key => key.EndsWith(".raw", StringComparison.OrdinalIgnoreCase) || key.EndsWith(".png", StringComparison.OrdinalIgnoreCase)));
            EditorWidgets.DragFloat2("Center (X, Z)", ref center, 0.2f);
            center = Vector2.Clamp(center, new(-100000), new(100000));
            EditorWidgets.DragFloat("Size (m)", ref size, 0.2f, 0.01f, 100000, flags: ImGuiSliderFlags.AlwaysClamp);
            EditorWidgets.DragFloat("Height (m)", ref height, 0.05f, -10000, 10000, flags: ImGuiSliderFlags.AlwaysClamp);
            EditorWidgets.DragFloat("Rotation (°)", ref rotation, 1, -360, 360, flags: ImGuiSliderFlags.AlwaysClamp);
            EditorWidgets.DragFloat("Falloff", ref falloff, 0.01f, 0, 1, flags: ImGuiSliderFlags.AlwaysClamp);
            if (blend != TerrainLayerBlend.Add) EditorWidgets.DragFloat("Level (m)", ref level, 0.1f, -100000, 100000, flags: ImGuiSliderFlags.AlwaysClamp);
            return layer with { Stamp = stamp with { Image = image ?? stamp.Image, Center = center, Size = size, Height = height, RotationDegrees = rotation, Falloff = falloff, Level = level } };
        }
        if (layer.Spline is not { } spline)
        {
            EditorWidgets.EmptyState($"{layer.Sculpt?.TileCount ?? 0} tiles sculpted, {layer.Brushes?.Length ?? 0} strokes painted");
            return layer;
        }
        var node = SceneEditing.Traverse(_editScene.Root).FirstOrDefault(node => node.Id == spline.Node);
        var paths = SceneEditing.Traverse(_editScene.Root).Where(node => node.Components?.Path is not null).ToArray();
        if (EditorWidgets.BeginCombo("Spline", node?.Name ?? "Missing"))
        {
            foreach (var path in paths)
                if (EditorWidgets.SelectionRow($"{path.Name}##{path.Id}", path.Id == spline.Node)) spline = spline with { Node = path.Id };
            ImGui.EndCombo();
        }
        if (node is null) ImGui.TextWrapped("The node with the spline is gone, so the layer does nothing. Choose another one or remove the layer.");
        else if (EditorWidgets.Action("Select the spline")) _selection.Replace(node.Id);
        var river = spline.Kind == TerrainSplineKind.River;
        var (shoulder, fade, depth, bank) = (spline.Shoulder, spline.Falloff, spline.Depth, spline.Bank);
        EditorWidgets.DragFloat(river ? "Bank slope (m)" : "Shoulder (m)", ref shoulder, 0.05f, 0, 1000, flags: ImGuiSliderFlags.AlwaysClamp);
        EditorWidgets.DragFloat("Falloff (m)", ref fade, 0.1f, 0, 1000, flags: ImGuiSliderFlags.AlwaysClamp);
        EditorWidgets.DragFloat(river ? "Depth (m)" : "Below the road (m)", ref depth, 0.02f, -1000, 1000, flags: ImGuiSliderFlags.AlwaysClamp);
        if (river) EditorWidgets.DragFloat("Bank height (m)", ref bank, 0.02f, 0, 1000, flags: ImGuiSliderFlags.AlwaysClamp);
        var paints = spline.Layer is not null;
        var (material, strength, margin) = (spline.Layer ?? 0, spline.Strength, spline.PaintMargin);
        EditorWidgets.CheckProperty("Paint the ground", ref paints);
        if (paints)
        {
            LayerCombo("Paint with", ref material, settings);
            EditorWidgets.DragFloat("Paint strength", ref strength, 0.01f, 0, 1, flags: ImGuiSliderFlags.AlwaysClamp);
            EditorWidgets.DragFloat("Paint margin (m)", ref margin, 0.05f, 0, 1000, flags: ImGuiSliderFlags.AlwaysClamp);
        }
        var (clear, clearMargin) = (spline.ClearFoliage, spline.ClearMargin);
        EditorWidgets.CheckProperty("Clear foliage", ref clear);
        if (clear) EditorWidgets.DragFloat("Clear margin (m)", ref clearMargin, 0.05f, 0, 1000, flags: ImGuiSliderFlags.AlwaysClamp);
        return layer with
        {
            Spline = spline with
            {
                Shoulder = shoulder, Falloff = fade, Depth = depth, Bank = bank, Layer = paints ? material : null, Strength = strength, PaintMargin = margin,
                ClearFoliage = clear, ClearMargin = clearMargin,
            },
        };
    }
}
