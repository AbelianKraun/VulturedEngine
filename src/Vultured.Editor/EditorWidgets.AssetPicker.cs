using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal static partial class EditorWidgets
{
    /// <summary>What the open picker lists. It is made when it opens and when the search changes.</summary>
    private static string[] _assetMatches = [];

    /// <summary>
    /// A searchable combo for project assets. Decode previews only for visible results. <paramref name="choices"/> are listed
    /// only while it is open.
    /// </summary>
    internal static bool AssetPicker(string label, string? empty, ref string? value, IEnumerable<string> choices,
        ref string search, Func<string, string> display, Func<string, EditorIcon> icon, Func<string, AssetPreview?> preview)
    {
        var minimumWidth = ImGui.CalcItemWidth();
        var viewportWidth = ImGui.GetMainViewport().WorkSize.X;
        var width = MathF.Min(MathF.Max(minimumWidth, 340 * Scale), MathF.Max(1, viewportWidth - 16 * Scale));
        var thumbnail = value is { } selectedKey && ImGui.IsRectVisible(new Vector2(minimumWidth, ImGui.GetFrameHeight()))
            ? preview(selectedKey) : null;
        ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0), new Vector2(width, float.MaxValue));
        if (!BeginCombo(label, value is null ? empty ?? "Choose asset" : display(value), thumbnail)) return false;

        var appearing = ImGui.IsWindowAppearing();
        if (appearing)
        {
            search = "";
            ImGui.SetKeyboardFocusHere();
        }
        var searchChanged = Search("##assetSearch", "Search by name or folder", ref search, 256);
        var previous = value;
        var selected = false;
        if (empty is not null && SelectionRow(empty, value is null))
        {
            value = null;
            selected = true;
        }

        var query = search;
        if (appearing || searchChanged)
            _assetMatches = [.. choices.Where(key => TextFilter.Matches(key, query) || TextFilter.Matches(display(key), query)).Distinct(StringComparer.Ordinal)];
        var matches = _assetMatches;
        const int rowHeight = 38;
        var stride = rowHeight * Scale + ImGui.GetStyle().ItemSpacing.Y;
        var visibleRows = Math.Clamp(matches.Length, 1, 7);
        if (ImGui.BeginChild("##assetResults", new Vector2(0, visibleRows * stride + 2 * Scale)))
        {
            if (searchChanged) ImGui.SetScrollY(0);
            if (matches.Length == 0) ImGui.TextColored(EditorPalette.Muted, "No matching assets");
            else
            {
                foreach (var key in matches)
                {
                    ImGui.PushID(key);
                    var resultPreview = ImGui.IsRectVisible(new Vector2(ImGui.GetContentRegionAvail().X, rowHeight * Scale))
                        ? preview(key) : null;
                    if (IconSelectionRow(icon(key), display(key), key == value, height: rowHeight,
                        thumbnail: resultPreview is { Pixels: not null } or { Lines: not null }, preview: resultPreview))
                    {
                        value = key;
                        selected = true;
                    }
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) SetTooltip(key);
                    ImGui.PopID();
                }
            }
        }
        ImGui.EndChild();
        if (selected) ImGui.CloseCurrentPopup();
        ImGui.EndCombo();
        return value != previous;
    }
}

internal sealed partial class EditorApp
{
    private string _assetPickerSearch = "";

    private bool PickAsset(string label, string? empty, ref string? value, IEnumerable<string> choices) =>
        EditorWidgets.AssetPicker(label, empty, ref value, choices, ref _assetPickerSearch,
            key => ComponentEditing.AssetKeyLabel(key), key => AssetPreviewPath(key) is { } path ? AssetIcon(path) : EditorIcon.Box,
            key => AssetPreviewPath(key) is { } path ? Preview(path) : null);

    internal static string? AssetPreviewPath(string key)
    {
        if (LightProfile.BuiltInKeys.Contains(key)) return key;
        if (key.StartsWith("builtin:", StringComparison.Ordinal)) return null;
        if (key.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal)) return key[MaterialAssets.Prefix.Length..];
        if (!key.StartsWith("glb:", StringComparison.Ordinal)) return key;
        var split = key.IndexOf('#', 4);
        return split > 4 ? key[4..split] : null;
    }
}
