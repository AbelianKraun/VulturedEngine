using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    /// <summary>The explicit regions of the import draft as they are typed, and what is wrong with the text.</summary>
    private (SpriteRegion[] Regions, string Text, string? Error)? _regionText;
    /// <summary>The regions and clips of the selected image as it was last imported.</summary>
    private (string Key, SpriteSheet? Sheet)? _importSheet;
    private string[]? _sortingSource;
    private SortingLayers _sorting = new();

    /// <summary>The project's sorting layers, for the scene the editor shows.</summary>
    private SortingLayers SpriteLayers
    {
        get
        {
            if (!ReferenceEquals(Layers.SortingLayers, _sortingSource)) (_sortingSource, _sorting) = (Layers.SortingLayers, Layers.Sorting());
            return _sorting;
        }
    }

    /// <summary>The Sprite fields that need more than their type: choices from the texture and the project, and values that may be left out.</summary>
    private bool DrawSpriteField(Node node, ComponentType type, ComponentField field, JsonObject settings)
    {
        var name = field.Name;
        var label = ComponentEditing.FieldLabel(type, name);
        switch (name)
        {
            case "texture" or "normalMap" or "emissionMap":
                var image = settings[name]?.GetValue<string>();
                if (AssetCombo(label, "None", ref image, hdr: false)) settings[name] = image;
                return true;
            case "region":
                DrawRegionChoice(label, "Whole texture", SpriteSheetOf(node, settings), settings, name);
                return true;
            case "sortingLayer":
                var layer = settings[name]!.GetValue<string>();
                if (!EditorWidgets.BeginCombo(label, SpriteLayers.Contains(layer) ? layer : $"Missing: {layer}")) return true;
                foreach (var option in SpriteLayers.Names)
                    if (EditorWidgets.SelectionRow($"{option}##sorting", option == layer)) settings[name] = option;
                ImGui.EndCombo();
                return true;
            case "orderInLayer":
                var order = (int)settings[name]!.GetValue<short>();
                if (EditorWidgets.DragInt(label, ref order, 1)) settings[name] = (short)Math.Clamp(order, short.MinValue, short.MaxValue);
                return true;
            case "pivot":
                var pivot = settings[name].Deserialize<Vector2?>(Workspace.Json);
                if (Override("Override pivot", pivot is not null, () => Region()?.Pivot ?? new Vector2(0.5f))) return true;
                if (pivot is { } point && EditorWidgets.DragFloat2(label, ref point, 0.01f)) settings[name] = JsonSerializer.SerializeToNode(point, Workspace.Json);
                return true;
            case "borders":
                var borders = settings[name].Deserialize<Vector4?>(Workspace.Json);
                if (Override("Override borders", borders is not null, () => Region()?.Borders ?? Vector4.Zero)) return true;
                if (borders is { } edges && EditorWidgets.DragFloat4(label, ref edges, 0.1f)) settings[name] = JsonSerializer.SerializeToNode(Vector4.Max(edges, Vector4.Zero), Workspace.Json);
                return true;
            default:
                return false;
        }

        SpriteRegion? Region() => settings["region"]?.GetValue<string>() is { } key ? SpriteSheetOf(node, settings)?.Find(key) : null;

        bool Override<T>(string title, bool on, Func<T> initial)
        {
            if (!EditorWidgets.CheckProperty(title, ref on)) return false;
            settings[name] = on ? JsonSerializer.SerializeToNode(initial(), Workspace.Json) : null;
            return true;
        }
    }

    private SpriteSheet? SpriteSheetOf(Node node, JsonObject settings) =>
        (node.Runtime.Sprite?.Texture ?? (settings["texture"]?.GetValue<string>() is { Length: > 0 } key ? _editScene.ResolveSceneTexture?.Invoke(key, false) : null))?.Sprites;

    private static void DrawSpriteOutline(Node node, Sprite sprite)
    {
        var (min, max) = (sprite.LocalBox.Min, sprite.LocalBox.Max);
        ReadOnlySpan<Vector3> corners = [min, new(max.X, min.Y, 0), max, new(min.X, max.Y, 0)];
        for (var i = 0; i < corners.Length; i++)
            DebugDraw.Line(Vector3.Transform(corners[i], node.WorldMatrix), Vector3.Transform(corners[(i + 1) % corners.Length], node.WorldMatrix),
                new Vector4(0.37f, 0.82f, 1, 0.95f));
    }

    /// <summary>The ordered list of sorting layers in the project's layer draft.</summary>
    private void DrawSortingLayers()
    {
        EditorWidgets.Section(EditorIcon.Image, "Sprite sorting layers");
        var flat = _projectHeader.SceneView2D == true;
        if (EditorWidgets.CheckProperty("Scene view starts in 2D", ref flat)) Try(() => _projectHeader = _project.UpdateSceneView2D(flat));
        ImGui.SetItemTooltip("Projects made from a 2D template have it on. The 2D button over the scene view changes the mode for you alone.");
        ImGui.TextWrapped("From back to front. A sprite whose layer was removed or renamed sorts with Default.");
        var names = new List<string>(_layerDraft!.SortingLayers ?? [SortingLayers.Default]);
        var (from, to, remove) = (-1, -1, -1);
        for (var index = 0; index < names.Count; index++)
        {
            ImGui.PushID(index);
            var name = names[index];
            ImGui.BeginDisabled(name == SortingLayers.Default);
            // Default cannot be typed: the row would then lock itself.
            if (EditorWidgets.InputText($"{index + 1}###name", ref name, 65) && name != SortingLayers.Default) names[index] = name;
            ImGui.EndDisabled();
            if (EditorWidgets.IconButton(EditorIcon.ChevronUp, "Move back", index > 0)) (from, to) = (index, index - 1);
            ImGui.SameLine();
            if (EditorWidgets.IconButton(EditorIcon.ChevronDown, "Move forward", index < names.Count - 1)) (from, to) = (index, index + 1);
            ImGui.SameLine();
            if (EditorWidgets.IconButton(EditorIcon.Trash2, "Remove layer", name != SortingLayers.Default)) remove = index;
            ImGui.PopID();
        }
        if (from >= 0) (names[from], names[to]) = (names[to], names[from]);
        if (remove >= 0) names.RemoveAt(remove);
        if (names.Count < SortingLayers.MaxCount && EditorWidgets.Action("Add sorting layer")) names.Add(FreeName("Layer", names));
        if (!names.SequenceEqual(_layerDraft.SortingLayers ?? [SortingLayers.Default])) _layerDraft = _layerDraft with { SortingLayers = [.. names] };
    }

    private enum SpriteSlicing { None, Grid, Regions, Aseprite }

    /// <summary>The part of an image's import settings that cuts it into named regions.</summary>
    private void DrawSpriteImport(string key)
    {
        var sprites = _importDraft!.Sprites;
        var slicing = sprites is null ? SpriteSlicing.None : sprites.Aseprite is not null ? SpriteSlicing.Aseprite : sprites.Regions is null ? SpriteSlicing.Grid : SpriteSlicing.Regions;
        EditorWidgets.Section(EditorIcon.Image, "Sprites");
        if (EditorWidgets.Action("Open Sprite slicer")) Try(() => OpenSlicer(key));
        ImGui.SetItemTooltip("Cut the image with a grid, around its opaque parts or by hand, and set pivots and nine-slice borders on it.");
        if (EnumCombo("Slice into", ref slicing)) Try(() => sprites = slicing switch
        {
            SpriteSlicing.None => null,
            SpriteSlicing.Grid => (sprites ?? new()) with { Regions = null, Aseprite = null, CellWidth = Math.Max(1, sprites?.CellWidth is > 0 and var width ? width : 16),
                CellHeight = Math.Max(1, sprites?.CellHeight is > 0 and var height ? height : 16) },
            SpriteSlicing.Aseprite => (sprites ?? new()) with { Regions = null, Aseprite = Path.GetFileNameWithoutExtension(key) + ".json" },
            _ => (sprites ?? new()) with { Aseprite = null, Regions = SpriteSlicer.Regions(_assets, key, sprites) },
        });
        if (sprites?.Aseprite is { } sheet)
        {
            if (EditorWidgets.InputText("Aseprite JSON", ref sheet, 512)) sprites = sprites with { Aseprite = sheet };
            ImGui.SetItemTooltip("The JSON data file exported with this sheet, relative to the image's folder. Its tags become clips.");
            var canvas = sprites.Pivot;
            if (EditorWidgets.DragFloat2("Pivot", ref canvas, 0.01f)) sprites = sprites with { Pivot = canvas };
        }
        else if (sprites is { Regions: null })
        {
            sprites = sprites with
            {
                CellWidth = Whole("Cell width (px)", sprites.CellWidth, 1), CellHeight = Whole("Cell height (px)", sprites.CellHeight, 1),
                OffsetX = Whole("Offset X (px)", sprites.OffsetX), OffsetY = Whole("Offset Y (px)", sprites.OffsetY),
                SpacingX = Whole("Spacing X (px)", sprites.SpacingX), SpacingY = Whole("Spacing Y (px)", sprites.SpacingY),
            };
            var prefix = sprites.Prefix;
            if (EditorWidgets.InputText("Name prefix", ref prefix, 128)) sprites = sprites with { Prefix = prefix };
            var skip = sprites.SkipEmpty;
            if (EditorWidgets.CheckProperty("Skip empty cells", ref skip)) sprites = sprites with { SkipEmpty = skip };
            var pivot = sprites.Pivot;
            if (EditorWidgets.DragFloat2("Pivot", ref pivot, 0.01f)) sprites = sprites with { Pivot = pivot };
            var borders = sprites.Borders;
            if (EditorWidgets.DragFloat4("Borders (px)", ref borders, 0.1f)) sprites = sprites with { Borders = Vector4.Max(borders, Vector4.Zero) };
        }
        else if (sprites?.Regions is { } regions)
        {
            // The slicer or a reimport may have brought other regions, and the text follows them.
            if (_regionText is not { } typed || !ReferenceEquals(typed.Regions, regions)) typed = (regions, JsonSerializer.Serialize(regions, RegionJson), null);
            if (EditorWidgets.InputTextMultiline("Regions", ref typed.Text, 1 << 20, new Vector2(-1, 160 * Scale)))
                try
                {
                    typed = (JsonSerializer.Deserialize<SpriteRegion[]>(typed.Text, RegionJson) ?? [], typed.Text, null);
                    sprites = sprites with { Regions = typed.Regions };
                }
                catch (JsonException error) { typed.Error = error.Message; }
            if (typed.Error is { } wrong) EditorWidgets.ErrorText(wrong);
            _regionText = typed;
        }
        if (sprites is not null)
        {
            // The frames to choose from are those of the last save.
            var clips = sprites.Clips ?? [];
            if (_importSheet?.Key != key) _importSheet = (key, _assets.ReadSprites(key));
            var edited = DrawSpriteClips("Clips", clips, _importSheet!.Value.Sheet);
            edited = DrawImportPreview(key, edited);
            if (edited != clips) sprites = sprites with { Clips = edited.Length == 0 ? null : edited };
            sprites = sprites with
            {
                Extrude = Whole("Extrude (px)", sprites.Extrude, 0, SpriteImport.MaxMargin),
                Padding = Whole("Padding (px)", sprites.Padding, 0, SpriteImport.MaxMargin),
            };
            ImGui.SetItemTooltip("Extrude repeats each region's edge around it and Padding leaves room between regions, so neighbours do not bleed. Either packs the image again.");
        }
        if (sprites != _importDraft.Sprites) _importDraft = _importDraft with { Sprites = sprites };
    }

    private static readonly JsonSerializerOptions RegionJson = new(Workspace.Json) { WriteIndented = true };

    /// <summary>Edits the draft of the selected atlas. Nothing reaches the file before Save.</summary>
    private void DrawAtlas(string key)
    {
        var atlas = _atlasDraft!;
        EditorWidgets.Section(EditorIcon.Image, "Sprite atlas");
        ImGui.TextWrapped("Packs every image of a folder and its subfolders. Each becomes a region named by its path without extension.");
        var folder = atlas.Folder;
        if (EditorWidgets.InputText("Folder", ref folder, 512)) atlas = atlas with { Folder = folder };
        ImGui.SetItemTooltip("Relative to the folder of the atlas. Empty packs the atlas's own folder.");
        var pivot = atlas.Pivot;
        if (EditorWidgets.DragFloat2("Pivot", ref pivot, 0.01f)) atlas = atlas with { Pivot = pivot };
        atlas = atlas with
        {
            Extrude = Whole("Extrude (px)", atlas.Extrude, 0, SpriteImport.MaxMargin), Padding = Whole("Padding (px)", atlas.Padding, 0, SpriteImport.MaxMargin),
            MaxSize = Whole("Largest side (px)", atlas.MaxSize, 16, SpritePacker.MaxSize),
        };
        if (atlas.Images is { } only) EditorWidgets.WrappedText($"Packs {only.Length} chosen images: {string.Join(", ", only)}.");
        if (atlas.Images is not null && EditorWidgets.Action("Pack the whole folder")) atlas = atlas with { Images = null };
        _atlasDraft = atlas;
        if (EditorWidgets.Action("Pivots and borders")) Try(() => OpenSlicer(key));
        DrawSaveDraft("Save atlas", key, _atlas, static changed => changed.Validate(), () => _assets.ReadAtlas(key),
            changed => _assets.WriteAtlas(key, changed, overwrite: true), () => $"Saved {key} with {_assets.ReadSprites(key)?.Regions.Count ?? 0} regions");
    }

    private static int Whole(string label, int value, int min = 0, int max = 16384) =>
        EditorWidgets.DragInt(label, ref value, 1, min, max) ? Math.Clamp(value, min, max) : value;
}
