using System.Globalization;
using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private Tileset? _tilesetDraft;

    private static readonly (string Name, Vector2[] Points)[] TilePolygons =
    [
        ("Slope up", [new(0, 0), new(1, 0), new(1, 1)]),
        ("Slope down", [new(0, 0), new(1, 0), new(0, 1)]),
        ("Lower half", [new(0, 0), new(1, 0), new(1, 0.5f), new(0, 0.5f)]),
        ("Upper half", [new(0, 0.5f), new(1, 0.5f), new(1, 1), new(0, 1)]),
    ];

    /// <summary>Edits the draft of the selected tileset. Nothing reaches the file before Save.</summary>
    private void DrawTileset(string key)
    {
        var tileset = _tilesetDraft!;
        EditorWidgets.Section(EditorIcon.BrickWall, "Tileset");
        var texture = tileset.Texture;
        if (AssetCombo("Texture", "None", ref texture, hdr: false)) tileset = tileset with { Texture = texture };
        var normal = tileset.NormalMap;
        if (AssetCombo("Normal map", "None", ref normal, hdr: false)) tileset = tileset with { NormalMap = normal };
        var image = TilesetImage.Show(tileset.Texture, _assets);
        var sheet = image ? TilesetImage.Sheet : null;
        if (sheet is null) ImGui.TextWrapped("Choose a texture that is cut into regions: set Sprites in its import settings, or use a sprite atlas.");
        else if (EditorWidgets.Action("Add tiles from the texture")) tileset = TilemapEditing.WithRegions(tileset, sheet);
        if (sheet is not null) ImGui.SetItemTooltip("Adds one tile for each region that no tile shows yet.");

        for (var index = 0; index < tileset.Tiles.Length; index++)
        {
            ImGui.PushID(index);
            var tile = tileset.Tiles[index];
            var side = ImGui.GetFrameHeight();
            DrawTile(ImGui.GetWindowDrawList(), tile, image ? TilesetImage : null, ImGui.GetCursorScreenPos(), side, selected: false);
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + side + 4 * Scale);
            if (EditorWidgets.TreeRow(EditorIcon.BrickWall, $"{tile.Id}. {tile.Name}###tile", ImGuiTreeNodeFlags.SpanAvailWidth))
            {
                if (DrawTileDefinition(tileset, tile, sheet) is var edited && !ReferenceEquals(edited, tile))
                    tileset = tileset with { Tiles = Replace(tileset.Tiles, index, edited) };
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (EditorWidgets.Action("Add tile"))
        {
            var id = tileset.Tiles.Select(tile => tile.Id).DefaultIfEmpty().Max() + 1;
            tileset = tileset with { Tiles = [.. tileset.Tiles, new() { Id = id, Name = $"Tile {id}" }] };
        }
        _tilesetDraft = tileset;

        string? problem = null;
        try { tileset.Validate(); }
        catch (ArgumentException error) { problem = error.Message; }
        if (problem is not null) EditorWidgets.ErrorText(problem);
        ImGui.BeginDisabled(problem is not null);
        if (EditorWidgets.Action("Save tileset", EditorTone.Primary)) Try(() =>
        {
            using (_project.Lock()) _assets.WriteTileset(key, tileset, overwrite: true);
            RefreshAssetResources();
            Report($"Saved {key}");
        });
        ImGui.EndDisabled();
    }

    private TileDefinition? DrawTileDefinition(Tileset tileset, TileDefinition tile, SpriteSheet? sheet)
    {
        var name = tile.Name;
        if (EditorWidgets.InputText("Name", ref name, 65)) tile = tile with { Name = name };
        var id = tile.Id;
        if (EditorWidgets.InputInt("ID", ref id)) tile = tile with { Id = id };
        ImGui.SetItemTooltip("Maps store this number. Changing it empties the cells painted with the old one.");
        var region = tile.Region;
        if (RegionCombo("Region", sheet, ref region)) tile = tile with { Region = region };
        var weight = tile.Weight;
        if (EditorWidgets.DragFloat("Weight", ref weight, 0.05f, 0, 1000)) tile = tile with { Weight = weight };
        if (TextList("Variants", "region:weight, region", tile.Variants.Select(variant => Weighted(variant.Region, variant.Weight)), out var variants))
            tile = tile with { Variants = [.. variants.Select(ParseWeighted).Select(variant => new TileVariant(variant.Region, variant.Weight))] };
        if (TextList("Frames", "region, region", tile.Frames, out var frames)) tile = tile with { Frames = frames };
        var rate = tile.FrameRate;
        if (tile.Frames.Length > 0 && EditorWidgets.DragFloat("Frames per second", ref rate, 0.1f, 0.01f, 1000)) tile = tile with { FrameRate = rate };

        var collision = tile.Collision;
        if (EnumCombo("Collision", ref collision))
            tile = tile with { Collision = collision, Polygon = collision == TileCollision.Polygon && tile.Polygon.Length == 0 ? TilePolygons[0].Points : tile.Polygon };
        if (tile.Collision == TileCollision.Polygon)
        {
            if (EditorWidgets.BeginCombo("Shape", TilePolygons.FirstOrDefault(shape => shape.Points.SequenceEqual(tile.Polygon)).Name ?? "Custom"))
            {
                foreach (var (label, points) in TilePolygons)
                    if (EditorWidgets.SelectionRow(label, points.SequenceEqual(tile.Polygon))) tile = tile with { Polygon = points };
                ImGui.EndCombo();
            }
            if (TextList("Corners", "x y, x y, x y", tile.Polygon.Select(point => string.Create(CultureInfo.InvariantCulture, $"{point.X:0.###} {point.Y:0.###}")), out var corners)
                && corners.Select(ParsePoint).ToArray() is var parsed && parsed.All(point => point is not null))
                tile = tile with { Polygon = [.. parsed.Select(point => point!.Value)] };
        }
        var oneWay = tile.OneWay;
        if (tile.Collision != TileCollision.None && EditorWidgets.CheckProperty("One way", ref oneWay)) tile = tile with { OneWay = oneWay };
        var surface = tile.Surface;
        if (tile.Collision != TileCollision.None && PickSurface(ref surface)) tile = tile with { Surface = surface };
        var properties = string.Join('\n', tile.Properties.Select(property => $"{property.Key} = {property.Value}"));
        if (EditorWidgets.InputTextMultiline("Properties", ref properties, 4096, new Vector2(-1, 60 * Scale)))
            tile = tile with
            {
                Properties = properties.Split('\n').Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries)).Where(parts => parts[0].Length > 0)
                    .GroupBy(parts => parts[0]).ToDictionary(group => group.Key, group => group.Last() is [_, var value] ? value : ""),
            };
        ImGui.SetItemTooltip("One name = value on each line, for scripts.");
        tile = DrawTileRule(tileset, tile, sheet);
        return EditorWidgets.Action("Remove tile", EditorTone.Danger) ? null : tile;
    }

    private TileDefinition DrawTileRule(Tileset tileset, TileDefinition tile, SpriteSheet? sheet)
    {
        if (EditorWidgets.BeginCombo("Auto-tiling", tile.Rule is null ? "None" : RuleName(tile.Rule.Kind)))
        {
            if (EditorWidgets.SelectionRow("None", tile.Rule is null)) tile = tile with { Rule = null };
            foreach (var kind in Enum.GetValues<TileRuleKind>())
                if (EditorWidgets.SelectionRow(RuleName(kind), tile.Rule?.Kind == kind) && tile.Rule?.Kind != kind)
                    tile = tile with { Rule = new() { Kind = kind, ConnectsTo = tile.Rule?.ConnectsTo ?? [] } };
            ImGui.EndCombo();
        }
        if (tile.Rule is not { } rule) return tile;
        var slots = TileRules.SlotCount(rule.Kind);
        if (sheet is not null)
        {
            string? first = null;
            if (RegionCombo("Fill from region", sheet, ref first) && first is not null)
                Try(() => rule = TilemapEditing.RuleFrom(rule, sheet, first));
            EditorWidgets.SetItemTooltip($"Takes {slots} regions in the texture's order, starting from the one you choose.");
        }
        if (TextList("Connects to", "names or IDs of other tiles", rule.ConnectsTo.Select(other => tileset.Find(other)?.Name is { Length: > 0 } named ? named : $"{other}"), out var others))
            rule = rule with { ConnectsTo = [.. others.Select(other => tileset.Find(other)?.Id ?? (int.TryParse(other, out var number) ? number : 0)).Where(other => other > 0)] };
        if (TextList("Slot variants", "slot:region:weight", rule.Variants.Select(variant => $"{variant.Slot}:{Weighted(variant.Region, variant.Weight)}"), out var variants))
            rule = rule with
            {
                Variants = [.. variants.Select(text => text.Split(':', 2)).Where(parts => parts.Length == 2 && int.TryParse(parts[0], out _))
                    .Select(parts => (Slot: int.Parse(parts[0], CultureInfo.InvariantCulture), Image: ParseWeighted(parts[1])))
                    .Select(variant => new TileRuleVariant(variant.Slot, variant.Image.Region, variant.Image.Weight))],
            };
        if (EditorWidgets.TreeSection(EditorIcon.BrickWall, $"Images ({rule.Regions.Count(region => region is { Length: > 0 })} of {slots})###slots"))
        {
            for (var slot = 0; slot < slots; slot++)
            {
                var region = slot < rule.Regions.Length ? rule.Regions[slot] : null;
                if (RegionCombo($"{slot}. {TilemapEditing.Connections(rule.Kind, slot)}", sheet, ref region))
                {
                    var regions = rule.Regions.Concat(Enumerable.Repeat<string?>(null, slots)).Take(slots).ToArray();
                    regions[slot] = region;
                    rule = rule with { Regions = regions };
                }
            }
            ImGui.TreePop();
        }
        return ReferenceEquals(rule, tile.Rule) ? tile : tile with { Rule = rule };

        static string RuleName(TileRuleKind kind) => kind switch
        {
            TileRuleKind.Blob47 => "Blob, 47 images",
            TileRuleKind.Edge16 => "Sides, 16 images",
            _ => "Corners, 16 images",
        };
    }

    private static bool RegionCombo(string label, SpriteSheet? sheet, ref string? region)
    {
        if (!EditorWidgets.BeginCombo(label, region is null ? "None" : sheet is not null && sheet.Find(region) is null ? $"Missing: {region}" : region)) return false;
        var before = region;
        if (EditorWidgets.SelectionRow("None##none", region is null)) region = null;
        foreach (var option in sheet?.Regions ?? [])
            if (EditorWidgets.SelectionRow($"{option.Name}##region", option.Name == region)) region = option.Name;
        ImGui.EndCombo();
        return region != before;
    }

    /// <summary>A list typed on one line with commas. While it is being typed the field keeps the user's own text.</summary>
    private static bool TextList(string label, string hint, IEnumerable<string> values, out string[] edited)
    {
        var text = string.Join(", ", values);
        var changed = EditorWidgets.InputText(label, ref text, 8192);
        EditorWidgets.SetItemTooltip(hint);
        edited = changed ? text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : [];
        return changed;
    }

    private static string Weighted(string region, float weight) => weight == 1 ? region : string.Create(CultureInfo.InvariantCulture, $"{region}:{weight:0.###}");

    private static (string Region, float Weight) ParseWeighted(string text) =>
        text.LastIndexOf(':') is > 0 and var at && float.TryParse(text.AsSpan(at + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var weight)
            ? (text[..at].Trim(), weight) : (text, 1);

    private static Vector2? ParsePoint(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var x, var y]
        && float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var left)
        && float.TryParse(y, NumberStyles.Float, CultureInfo.InvariantCulture, out var up) ? new(left, up) : null;
}
