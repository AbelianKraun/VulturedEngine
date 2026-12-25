using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    /// <summary>A gesture in the scene view: where it started and the last cell it reached.</summary>
    private sealed record TileStroke(Guid Node, TileCell From, TileCell Last, bool Erase);

    private static readonly (TileTool Tool, EditorIcon Icon, string Tooltip)[] TileTools =
    [
        (TileTool.Brush, EditorIcon.Paintbrush, "Brush. Hold Ctrl to erase."),
        (TileTool.Rectangle, EditorIcon.Square, "Rectangle. Hold Ctrl to erase."),
        (TileTool.Fill, EditorIcon.PaintBucket, "Fill the connected cells that hold the same tile"),
        (TileTool.Eraser, EditorIcon.Eraser, "Eraser"),
        (TileTool.Picker, EditorIcon.Pipette, "Pick the tile under the pointer"),
    ];

    private bool _tilePaletteOpen, _focusTilePalette;
    private int _tileLayer;
    private int _tile;
    private string _tileSearch = "";
    private TileStroke? _tileStroke;
    private TilePalette TilePalette => field ??= Own(new TilePalette(Device, Ui));
    /// <summary>The image of the tileset in the Inspector, which can be another than the palette's in the same frame.</summary>
    private TilePalette TilesetImage => field ??= Own(new TilePalette(Device, Ui));

    /// <summary>The Tilemap fields that need more than their type.</summary>
    private bool DrawTilemapField(JsonObject settings, string name)
    {
        switch (name)
        {
            case "tileset":
                var key = settings[name]?.GetValue<string>();
                if (PickAsset("Tileset", "None", ref key, _assetFiles.Where(ProjectAssets.IsTileset))) settings[name] = key;
                ImGui.BeginDisabled(!Editing);
                if (EditorWidgets.Action("Open tile palette", EditorTone.Primary)) _tilePaletteOpen = _focusTilePalette = true;
                ImGui.EndDisabled();
                if (_play is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("Stop Play to paint tiles.");
                return true;
            case "layers":
                DrawTilemapLayers(settings);
                return true;
            case "collisionLayer":
                var layer = settings[name]!.GetValue<int>();
                if (SelectLayer("Collision layer", Layers, ref layer)) settings[name] = layer;
                return true;
            default:
                return false;
        }
    }

    private void DrawTilemapLayers(JsonObject settings)
    {
        var layers = settings["layers"].Deserialize<TilemapLayer[]>(Workspace.Json)!;
        if (!EditorWidgets.TreeSection(EditorIcon.Layers, $"Layers ({layers.Length})")) return;
        var next = layers;
        for (var index = 0; index < layers.Length; index++)
        {
            ImGui.PushID(index);
            if (EditorWidgets.TreeSection(EditorIcon.BrickWall, $"{index}. {layers[index].Name}###layer"))
            {
                if (DrawTilemapLayer(layers[index], layers) is var edited && edited != layers[index]) next = [.. layers[..index], edited, .. layers[(index + 1)..]];
                if (index > 0 && EditorWidgets.Action("Move up")) next = Moved(index, index - 1);
                if (index > 0) ImGui.SameLine();
                if (index < layers.Length - 1 && EditorWidgets.Action("Move down")) next = Moved(index, index + 1);
                if (index < layers.Length - 1) ImGui.SameLine();
                if (EditorWidgets.Action("Remove layer", EditorTone.Danger)) next = [.. layers[..index], .. layers[(index + 1)..]];
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (layers.Length < TilemapSettings.MaxLayers && EditorWidgets.Action("Add layer")) next = [.. layers, TilemapEditing.NewLayer(layers)];
        if (next != layers) settings["layers"] = JsonSerializer.SerializeToNode(next, Workspace.Json);
        ImGui.TreePop();

        TilemapLayer[] Moved(int from, int to)
        {
            var copy = layers.ToArray();
            (copy[from], copy[to]) = (copy[to], copy[from]);
            return copy;
        }
    }

    private TilemapLayer DrawTilemapLayer(TilemapLayer layer, TilemapLayer[] layers)
    {
        var name = layer.Name;
        if (CommitText("Name", ref name) && !string.IsNullOrWhiteSpace(name))
        {
            if (layers.Any(other => other.Name == name)) Report($"The map already has a layer named '{name}'.", error: true);
            else layer = layer with { Name = name };
        }
        var visible = layer.Visible;
        if (EditorWidgets.CheckProperty("Visible", ref visible)) layer = layer with { Visible = visible };
        if (EditorWidgets.BeginCombo("Sorting layer", SpriteLayers.Contains(layer.SortingLayer) ? layer.SortingLayer : $"Missing: {layer.SortingLayer}"))
        {
            foreach (var option in SpriteLayers.Names)
                if (EditorWidgets.SelectionRow($"{option}##sorting", option == layer.SortingLayer)) layer = layer with { SortingLayer = option };
            ImGui.EndCombo();
        }
        var order = (int)layer.OrderInLayer;
        if (EditorWidgets.DragInt("Order in layer", ref order, 1)) layer = layer with { OrderInLayer = (short)Math.Clamp(order, short.MinValue, short.MaxValue) };
        var tint = layer.Tint;
        if (EditorWidgets.ColorEdit4("Tint", ref tint, ColorFlags)) layer = layer with { Tint = tint };
        var lit = layer.Lit;
        if (EditorWidgets.CheckProperty("Take scene lights", ref lit)) layer = layer with { Lit = lit };
        var strength = layer.NormalStrength;
        if (layer.Lit && EditorWidgets.DragFloat("Normal strength", ref strength, 0.01f, 0, 10)) layer = layer with { NormalStrength = strength };
        var collision = layer.Collision;
        if (EditorWidgets.CheckProperty("Collision", ref collision)) layer = layer with { Collision = collision };
        return layer;
    }

    /// <summary>The tools, the layers and the tiles for painting the selected tilemap in the scene view.</summary>
    private void DrawTilePalette()
    {
        if (!_tilePaletteOpen) return;
        PlaceOverSceneView(new(320, 420));
        if (_focusTilePalette) ImGui.SetNextWindowFocus();
        _focusTilePalette = false;
        var visible = EditorWidgets.BeginPanel("Tile palette", ref _tilePaletteOpen);
        try { if (visible) DrawTilePaletteContent(); }
        finally { EditorWidgets.EndPanel(); }
    }

    private Node? _activeNode;

    /// <summary>The active node of the selection in the edited scene, looked up again only when it is another or has left the scene.</summary>
    private Node? ActiveNode
    {
        get
        {
            if (_selection.Active is not { } id) return null;
            var top = _activeNode;
            while (top?.Parent is { } parent) top = parent;
            if (_activeNode?.Id != id || top != _editScene.Root) _activeNode = SceneEditing.Traverse(_editScene.Root).FirstOrDefault(node => node.Id == id);
            return _activeNode;
        }
    }

    private Node? SelectedTilemap => _selection.Ids.Count == 1 && ActiveNode is { Components.Tilemap: not null } node ? node : null;

    private void DrawTilePaletteContent()
    {
        if (SelectedTilemap is not { } node)
        {
            EditorWidgets.EmptyState("Select an object with a Tilemap. Add in the Hierarchy makes one.");
            return;
        }
        var settings = node.Components!.Tilemap!;
        _tileLayer = Math.Clamp(_tileLayer, 0, Math.Max(0, settings.Layers.Length - 1));
        if (EditorWidgets.Segment("##select", EditorIcon.MousePointerClick, "Select objects instead of painting", _brushes.Tile is null)) _brushes.Pick(null);
        foreach (var (tool, icon, tooltip) in TileTools)
        {
            EditorWidgets.NextSegment();
            if (EditorWidgets.Segment($"##{tool}", icon, tooltip, _brushes.Tile == tool)) _brushes.Pick(tool);
        }

        EditorWidgets.Section(EditorIcon.Layers, "Layers");
        for (var index = 0; index < settings.Layers.Length; index++)
        {
            ImGui.PushID(index);
            var layer = settings.Layers[index];
            var at = index;
            if (EditorWidgets.IconButton(layer.Visible ? EditorIcon.Eye : EditorIcon.EyeOff, layer.Visible ? "Hide layer" : "Show layer"))
                Try(() => MutateNode($"{(layer.Visible ? "Hide" : "Show")} layer {layer.Name}", node, () => node.Runtime.Tilemap!.EditLayer(at, old => old with { Visible = !old.Visible })));
            ImGui.SameLine();
            if (EditorWidgets.SelectionRow($"{layer.Name}##layer", _tileLayer == index)) _tileLayer = index;
            ImGui.PopID();
        }
        if (settings.Layers.Length < TilemapSettings.MaxLayers && EditorWidgets.Action("Add layer"))
        {
            Try(() => MutateNode($"Add a layer to {node.Name}", node, () => node.Runtime.Tilemap!.AddLayer(TilemapEditing.NewLayer(settings.Layers))));
            _tileLayer = node.Components.Tilemap!.Layers.Length - 1;
        }

        EditorWidgets.Section(EditorIcon.BrickWall, "Tiles");
        // A map that was just added is bound by the next picture of the scene, after this window.
        if (node.Runtime.Tilemap!.Bind(_editScene).Tileset is not { } tileset)
        {
            EditorWidgets.EmptyState(settings.Tileset is { Length: > 0 } key ? $"The tileset {key} cannot be read. The Console says why."
                : "Choose a tileset in the Tilemap component. Create one from New in the Assets panel.");
            return;
        }
        EditorWidgets.Search("##tileSearch", "Search tiles", ref _tileSearch, 64);
        if (ImGui.BeginChild("##tiles")) DrawTiles(tileset);
        ImGui.EndChild();
    }

    private void DrawTiles(Tileset tileset)
    {
        var image = TilePalette.Show(tileset.Texture, _assets);
        var side = 40 * Scale;
        var gap = 4 * Scale;
        var columns = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + gap) / (side + gap)));
        var shown = 0;
        foreach (var tile in tileset.Tiles)
        {
            if (_tileSearch.Trim() is { Length: > 0 } query && !tile.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            if (shown++ % columns > 0) ImGui.SameLine(0, gap);
            ImGui.PushID(tile.Id);
            var start = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton("##tile", new Vector2(side), ImGuiButtonFlags.EnableNav))
            {
                _tile = tile.Id;
                if (_brushes.Tile is null or TileTool.Eraser or TileTool.Picker) _brushes.Pick(TileTool.Brush);
            }
            if (ImGui.IsItemVisible()) DrawTile(ImGui.GetWindowDrawList(), tile, image ? TilePalette : null, start, side, _tile == tile.Id);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(DescribeTile(tile, image ? TilePalette.Sheet : null, image));
            ImGui.PopID();
        }
        if (shown == 0) EditorWidgets.EmptyState(tileset.Tiles.Length == 0 ? "The tileset has no tiles." : "No tiles match.");
    }

    private void DrawTile(ImDrawListPtr draw, TileDefinition tile, TilePalette? image, Vector2 start, float side, bool selected)
    {
        var end = start + new Vector2(side);
        draw.AddRectFilled(start, end, ImGui.GetColorU32(ImGuiCol.FrameBg));
        if (image is not null && TilemapEditing.MissingRegion(tile, image.Sheet) is not null)
        {
            var warning = EditorWidgets.Glyph(EditorIcon.TriangleAlert);
            draw.AddText(start + (new Vector2(side) - ImGui.CalcTextSize(warning)) / 2, Color(Warning), warning);
        }
        else if (image is not null)
        {
            var (min, max) = image.Coordinates(TilemapEditing.Icon(tile));
            draw.AddImage(image.Image, start, end, min, max);
        }
        else draw.AddText(start + new Vector2(4 * Scale), ImGui.GetColorU32(ImGuiCol.Text), tile.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (selected || ImGui.IsItemHovered()) draw.AddRect(start, end, Color(Accent with { W = selected ? 1 : 0.5f }), 0, ImDrawFlags.None, 2 * Scale);
    }

    private static string DescribeTile(TileDefinition tile, SpriteSheet? sheet, bool shown)
    {
        var text = $"{tile.Name} ({tile.Id})";
        if (shown && TilemapEditing.MissingRegion(tile, sheet) is { } missing) text += $"\nMissing region: {missing}";
        if (tile.Rule is { } rule) text += $"\nRule: {ComponentEditing.FieldLabel(rule.Kind.ToString())}";
        if (tile.Frames.Length > 0) text += FormattableString.Invariant($"\n{tile.Frames.Length} frames at {tile.FrameRate:0.#} per second");
        if (tile.Collision != TileCollision.None) text += $"\nCollision: {tile.Collision.ToString().ToLowerInvariant()}{(tile.OneWay ? ", one way" : "")}";
        return tile.Properties.Aggregate(text, (all, property) => $"{all}\n{property.Key} = {property.Value}");
    }

    /// <summary>Paints the selected tilemap with the palette's tool. True while the pointer belongs to it.</summary>
    private bool HandleTileBrush(Node? selected, bool overView, Vector2 mouse, Vector2 size)
    {
        if (!Editing || !_tilePaletteOpen || _brushes.Tile is not { } tool || selected?.Components?.Tilemap is not { } settings
            || _tileLayer >= settings.Layers.Length || selected.Runtime.Tilemap is not { } map || !overView && _tileStroke is null)
        {
            _tileStroke = null;
            return false;
        }
        var clicked = overView && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        if (_tileStroke?.Node != selected.Id || ImGui.IsKeyPressed(ImGuiKey.Escape, repeat: false)) _tileStroke = null;
        var cell = TilemapEditing.CellAt(selected, settings.CellSize, _viewCamera.ScreenPointToRay(mouse, size));
        var layer = settings.Layers[_tileLayer].Name;
        if (cell is { } at)
        {
            if (clicked && !TilemapEditing.CanPaint(tool, ImGui.GetIO().KeyCtrl, map.Tileset, _tile)) Report("Choose a tile of this map's tileset in the palette first.");
            else if (clicked)
                switch (tool)
                {
                    case TileTool.Picker:
                        if (TilemapEditing.Pick(settings, _tileLayer, at) is not { } picked) break;
                        (_tileLayer, _tile) = (picked.Layer, picked.Tile);
                        _brushes.Pick(TileTool.Brush);
                        break;
                    case TileTool.Fill:
                        if (map.Bounds is not { } bounds || at.X < bounds.Min.X || at.Y < bounds.Min.Y || at.X > bounds.Max.X || at.Y > bounds.Max.Y)
                            Report("Fill works inside the area that already has tiles. Use the rectangle to start one.");
                        else Try(() => MutateNode($"Fill {layer} of {selected.Name}", selected, () => map.FloodFill(_tileLayer, at, _tile)));
                        break;
                    default:
                        var erase = tool == TileTool.Eraser || ImGui.GetIO().KeyCtrl;
                        _tileStroke = new(selected.Id, at, at, erase);
                        if (tool != TileTool.Rectangle) Stroke(at, at, erase, continuing: false);
                        break;
                }
            else if (_tileStroke is { } stroke && stroke.Last != at && ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (tool != TileTool.Rectangle) Stroke(stroke.Last, at, stroke.Erase, continuing: true);
                _tileStroke = stroke with { Last = at };
            }
            var from = tool == TileTool.Rectangle && _tileStroke is { } box ? box.From : at;
            DrawCellOutline(selected, settings.CellSize, from, at, _tileStroke?.Erase ?? tool == TileTool.Eraser);
        }
        if (_tileStroke is not { } ended || ImGui.IsMouseDown(ImGuiMouseButton.Left)) return true;
        _tileStroke = null;
        if (tool == TileTool.Rectangle)
            Try(() => MutateNode($"{(ended.Erase ? "Erase" : "Fill")} a rectangle of {selected.Name}", selected,
                () => map.Fill(_tileLayer, ended.From, ended.Last, ended.Erase ? 0 : _tile)));
        return true;

        void Stroke(TileCell from, TileCell to, bool erase, bool continuing) =>
            Try(() => MutateNode($"{(erase ? "Erase" : "Paint")} {layer} of {selected.Name}", selected,
                () => map.SetTiles(_tileLayer, TilemapEditing.Line(from, to).Select(each => (each, erase ? 0 : _tile))), mergeUndo: continuing));
    }

    private void DrawCellOutline(Node node, Vector2 cellSize, TileCell a, TileCell b, bool erase)
    {
        var min = new Vector2(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)) * cellSize;
        var max = new Vector2(Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1) * cellSize;
        DrawFlatBox(node, new(new(min, 0), new(max, 0)), erase ? Error : Accent);
    }

    private static void DrawFlatBox(Node node, Aabb box, Vector4 color)
    {
        ReadOnlySpan<Vector3> corners = [box.Min, new(box.Max.X, box.Min.Y, 0), box.Max, new(box.Min.X, box.Max.Y, 0)];
        for (var i = 0; i < corners.Length; i++)
            DebugDraw.Line(Vector3.Transform(corners[i], node.WorldMatrix), Vector3.Transform(corners[(i + 1) % corners.Length], node.WorldMatrix), color);
    }
}
