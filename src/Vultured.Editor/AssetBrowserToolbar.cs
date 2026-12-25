using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private bool DrawAssetToolbar(AssetBrowserLayout layout)
    {
        if (layout.InlineZoom ? EditorWidgets.Toolbar(EditorIcon.Plus, "New") : EditorWidgets.IconButton(EditorIcon.Plus, "New asset"))
            ImGui.OpenPopup("New asset");
        var import = false;
        if (layout.InlineZoom)
        {
            ImGui.SameLine();
            import = layout.InlineFilters ? EditorWidgets.Toolbar(EditorIcon.Upload, "Import")
                : EditorWidgets.IconButton(EditorIcon.Upload, "Import a file");
        }
        if (layout.InlineFilters)
        {
            ImGui.SameLine();
            if (EditorWidgets.IconButton(EditorIcon.RotateCw, "Refresh assets")) Try(RefreshAssetResources);
        }
        if (layout.LocationWidth > 0)
        {
            ImGui.SameLine();
            if (EditorWidgets.IconButton(EditorIcon.ArrowUp, "Up one folder", _assetFolder.Length != 0))
                OpenAssetFolder(ParentFolder(_assetFolder), reveal: true);
        }
        ImGui.SameLine();
        DrawAssetLocation(layout.LocationWidth);
        ImGui.SameLine();

        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var icon = EditorWidgets.RowHeight * Scale;
        var pair = 2 * icon + EditorWidgets.SegmentGap * Scale;
        var scope = layout.ScopeLabels ? EditorWidgets.ToolbarWidth(EditorIcon.Folder, "This folder")
            + EditorWidgets.ToolbarWidth(EditorIcon.Layers, "Project") + EditorWidgets.SegmentGap * Scale : pair;
        var reserve = icon + spacing;
        if (layout.InlineZoom) reserve += pair + spacing;
        if (layout.InlineFilters) reserve += 116 * Scale + scope + 2 * spacing;
        else if (layout.LocationWidth > 0) reserve += icon + spacing;

        var search = MathF.Max(1, ImGui.GetContentRegionAvail().X - reserve);
        ImGui.BeginGroup();
        FocusSearch(EditorCommand.FindAssets);
        EditorWidgets.Search("##assetSearch", search > 214 * Scale ? "Search by name or folder" : "Search", ref _assetSearch, 256, out var enter, search);
        ImGui.EndGroup();
        if (layout.InlineFilters)
        {
            ImGui.SameLine();
            DrawAssetType(116 * Scale);
            ImGui.SameLine();
            DrawAssetScope(layout.ScopeLabels);
        }
        else if (layout.LocationWidth > 0)
        {
            ImGui.SameLine();
            if (EditorWidgets.Segment("##filters", EditorIcon.Filter, "Filter by type and scope", _assetType != AssetType.All || _assetScope == AssetScope.Project))
                ImGui.OpenPopup("Asset filters");
            if (EditorWidgets.BeginPopup("Asset filters"))
            {
                DrawAssetFilterMenu();
                ImGui.EndPopup();
            }
        }
        if (layout.InlineZoom)
        {
            ImGui.SameLine();
            DrawAssetZoom();
        }
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Ellipsis, "Asset browser options")) ImGui.OpenPopup("Asset options");
        var missing = false;
        if (EditorWidgets.BeginPopup("Asset options"))
        {
            if (layout.LocationWidth == 0) DrawAssetFilterMenu();
            if (!layout.InlineZoom)
            {
                DrawAssetZoom();
                ImGui.Separator();
                import = ImGui.MenuItem("Import a file…");
            }
            if (!layout.InlineFilters && ImGui.MenuItem("Refresh assets")) Try(RefreshAssetResources);
            missing = ImGui.MenuItem("Find missing assets");
            DrawRevealAsset(_assetFolder, folder: true);
            ImGui.Separator();
            if (ImGui.MenuItem("List view", "", AssetView.IsList)) SetAssetZoom(AssetBrowserView.ListZoom);
            if (ImGui.MenuItem("Grid view", "", !AssetView.IsList)) SetAssetZoom(AssetBrowserView.DefaultZoom);
            if (ImGui.MenuItem("Clear filters", "", false, AssetView.Filtering)) ClearAssetFilters();
            ImGui.EndPopup();
        }
        if (import) ImGui.OpenPopup("Import file");
        DrawAssetImport();
        if (missing) Try(() =>
        {
            _missingAssets = _assets.MissingReferences();
            ImGui.OpenPopup("Missing assets");
        });
        if (EditorWidgets.BeginDialog("Missing assets", 460))
        {
            if (_missingAssets is { Length: > 0 } items)
                foreach (var item in items) EditorWidgets.WrappedText($"{item.Document} → {item.Reference}");
            else ImGui.TextUnformatted("All saved asset references resolve.");
            if (EditorWidgets.Dialog("Close") || ImGui.IsKeyPressed(ImGuiKey.Escape)) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        return enter;
    }

    private void DrawAssetLocation(float width)
    {
        string? destination = null;
        var path = ProjectFolder(_assetFolder);
        if (width > 0) ImGui.SetNextItemWidth(width * Scale);
        else if (EditorWidgets.IconButton(EditorIcon.FolderOpen, path)) ImGui.OpenPopup("Browse folders");
        ImGui.SetNextWindowSizeConstraints(new Vector2(220, 0) * Scale, new Vector2(420, 360) * Scale);
        var name = _assetFolder.Length > 0 ? Path.GetFileName(_assetFolder) : ScriptSources.Root;
        if (width > 0 ? EditorWidgets.BeginCombo("##assetLocation", EditorWidgets.Label(EditorIcon.FolderOpen, DisplayName(name)))
            : EditorWidgets.BeginPopup("Browse folders"))
        {
            DrawPath(_assetFolder);
            if (_assetFolders.Contains(_assetFolder))
            {
                ImGui.Separator();
                foreach (var folder in _assetFolders[_assetFolder]) Folder(folder);
            }
            if (width > 0) ImGui.EndCombo();
            else ImGui.EndPopup();
            if (destination is not null) OpenAssetFolder(destination, reveal: true);
        }
        else if (width > 0 && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(path);

        void DrawPath(string folder)
        {
            if (folder.Length > 0) DrawPath(ParentFolder(folder));
            Folder(folder);
        }

        void Folder(string folder)
        {
            ImGui.PushID(folder);
            var active = folder == _assetFolder;
            if (EditorWidgets.IconSelectionRow(active ? EditorIcon.FolderOpen : EditorIcon.Folder,
                ProjectFolder(folder), active, height: 26)) destination = folder;
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(ProjectFolder(folder));
            ImGui.PopID();
        }
    }

    private void DrawAssetType(float width)
    {
        ImGui.SetNextItemWidth(width);
        if (EditorWidgets.BeginCombo("##assetType", AssetBrowserView.Label(_assetType)))
        {
            foreach (var type in Enum.GetValues<AssetType>())
                if (EditorWidgets.SelectionRow(AssetBrowserView.Label(type), type == _assetType)) _assetType = type;
            ImGui.EndCombo();
        }
    }

    private void DrawAssetFilterMenu()
    {
        DrawAssetType(192 * Scale);
        DrawAssetScope(labels: true);
        if (EditorWidgets.Action("Clear filters")) ClearAssetFilters();
    }

    private void DrawAssetScope(bool labels)
    {
        Option(EditorIcon.Folder, "This folder", AssetScope.Folder, "Search the open folder and its subfolders");
        EditorWidgets.NextSegment();
        Option(EditorIcon.Layers, "Project", AssetScope.Project, "Search every folder in Assets");

        void Option(EditorIcon icon, string label, AssetScope scope, string tooltip)
        {
            var active = _assetScope == scope;
            if (labels ? EditorWidgets.Toolbar(icon, label, active ? EditorTone.Primary : EditorTone.Secondary)
                : EditorWidgets.Segment(label, icon, tooltip, active)) _assetScope = scope;
            if (labels && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(tooltip);
        }
    }

    private void DrawAssetZoom()
    {
        var zoom = _preferences.AssetZoom;
        ImGui.BeginDisabled(zoom <= AssetBrowserView.ListZoom);
        if (EditorWidgets.Segment("##zoomOut", EditorIcon.ZoomOut, zoom == 1 ? "Zoom out to list" : "Zoom out (Ctrl+wheel)"))
            SetAssetZoom(zoom - 1);
        ImGui.EndDisabled();
        EditorWidgets.NextSegment();
        ImGui.BeginDisabled(zoom >= AssetBrowserView.MaxZoom);
        if (EditorWidgets.Segment("##zoomIn", EditorIcon.ZoomIn, zoom == 0 ? "Zoom in to grid" : "Zoom in (Ctrl+wheel)"))
            SetAssetZoom(zoom + 1);
        ImGui.EndDisabled();
    }

    private void DrawAssetImport()
    {
        if (!EditorWidgets.BeginDialog("Import file", 480)) return;
        EditorWidgets.WrappedText($"Import into {ProjectFolder(_assetFolder)}");
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        var enter = EditorWidgets.InputTextWithHint("##importFile", "Paste a file path", ref _assetFile, 1024, ImGuiInputTextFlags.EnterReturnsTrue);
        EditorWidgets.EmptyState("You can also drop files directly into the editor.");
        var ready = !string.IsNullOrWhiteSpace(_assetFile);
        if (EditorWidgets.Dialog("Import", EditorTone.Primary, ready) || enter && ready)
        {
            ImportFileFromField();
            if (_assetFile.Length == 0) ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (EditorWidgets.CancelDialog())
        {
            _assetFile = "";
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }
}
