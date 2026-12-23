using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>The template cards of the New project form, with a row to add a zipped template.</summary>
internal sealed class TemplatePicker
{
    private const float CardWidth = 190;
    private const float TextHeight = 84;

    private readonly ProjectTemplates _store;
    private readonly TemplatePreviews _previews;
    private ProjectTemplate[] _templates = [];
    private string _zip = "";
    private bool _adding;
    private string _error = "";

    public TemplatePicker(ProjectTemplates store, TemplatePreviews previews)
    {
        (_store, _previews) = (store, previews);
        Refresh(ProjectTemplates.Default);
    }

    public ProjectTemplate? Selected { get; private set; }

    private void Refresh(string? select)
    {
        _templates = _store.List();
        Selected = _templates.FirstOrDefault(template => template.Id == select) ?? _templates.FirstOrDefault();
        _previews.Load(_templates);
    }

    /// <summary>Draws the cards in as many columns as <paramref name="size"/> holds, scrolling when they are taller.</summary>
    public void Draw(Vector2 size)
    {
        var scale = EditorStyle.Scale;
        if (ImGui.BeginChild("##templates", size))
        {
            DrawHeader(scale);
            var gap = 10 * scale;
            var width = ImGui.GetContentRegionAvail().X;
            var columns = Math.Max(1, (int)((width + gap) / (CardWidth * scale + gap)));
            var card = MathF.Floor((width - gap * (columns - 1)) / columns);
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(gap));
            for (var index = 0; index < _templates.Length; index++)
            {
                if (index % columns > 0) ImGui.SameLine();
                ImGui.PushID(index);
                if (Card(_templates[index], new(card, MathF.Floor(card * 9 / 16) + TextHeight * scale))) Selected = _templates[index];
                ImGui.PopID();
            }
            ImGui.PopStyleVar();
            if (_templates.Length == 0) EditorWidgets.EmptyState("No templates found. Reinstall the editor or add one from a zip file.");
        }
        ImGui.EndChild();
    }

    private void DrawHeader(float scale)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(EditorPalette.Muted, "Template");
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Plus, _adding ? "Hide the zip file field" : "Add a template from a zip file")) _adding = !_adding;
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.FolderOpen, "Open your templates folder"))
            Try(() =>
            {
                Directory.CreateDirectory(_store.UserFolder);
                AssetLocation.Open(_store.UserFolder, folder: true);
            });
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.RotateCw, "Read the templates again")) Refresh(Selected?.Id);
        if (_adding)
        {
            ImGui.SetNextItemWidth(-112 * scale);
            var enter = EditorWidgets.InputTextWithHint("##templateZip", "Path of a template .zip file", ref _zip, 2048,
                ImGuiInputTextFlags.EnterReturnsTrue);
            ImGui.SameLine();
            var path = _zip.Trim().Trim('"');
            if (EditorWidgets.Dialog("Add", enabled: path.Length > 0) || enter && path.Length > 0)
                Try(() =>
                {
                    Refresh(_store.Import(path).Id);
                    _zip = "";
                    _adding = false;
                });
        }
        if (_error.Length > 0) EditorWidgets.ErrorText(_error);
    }

    private void Try(Action action)
    {
        _error = "";
        try { action(); }
        catch (Exception error) when (ProjectTemplates.IsExpected(error)) { _error = error.Message; }
    }

    private bool Card(ProjectTemplate template, Vector2 size)
    {
        var scale = EditorStyle.Scale;
        var selected = template == Selected;
        var min = ImGui.GetCursorScreenPos();
        var max = min + size;
        var clicked = ImGui.InvisibleButton("##card", size, ImGuiButtonFlags.EnableNav);
        if (!ImGui.IsItemVisible()) return clicked;
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        var rounding = 7 * scale;
        var muted = ImGui.GetColorU32(EditorPalette.Muted);
        draw.AddRectFilled(min, max, ImGui.GetColorU32(selected || hovered ? ImGuiCol.HeaderHovered : ImGuiCol.FrameBg), rounding);
        var border = 2 * scale;
        var image = new Vector2(max.X - border, min.Y + MathF.Floor(size.X * 9 / 16));
        if (!_previews.Draw(draw, template, min + new Vector2(border), image, rounding - border))
        {
            var glyph = EditorWidgets.Label(EditorIcon.Box, "");
            draw.AddText(min + (image - min - ImGui.CalcTextSize(glyph)) / 2, muted, glyph);
        }
        var text = new Vector2(min.X + 10 * scale, image.Y + 7 * scale);
        var room = size.X - 20 * scale;
        ImGui.PushFont(EditorFonts.Semibold);
        draw.AddText(text, ImGui.GetColorU32(template.Problem is null ? ImGuiCol.Text : ImGuiCol.TextDisabled), EditorWidgets.FitLabel(template.Manifest.Name, room));
        ImGui.PopFont();
        var line = ImGui.GetTextLineHeight();
        var description = text + new Vector2(0, line + 3 * scale);
        draw.PushClipRect(description, description + new Vector2(room, 2 * line), true);
        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize(), description, muted, template.Manifest.Description, room);
        draw.PopClipRect();
        draw.AddText(new(text.X, max.Y - line - 7 * scale), ImGui.GetColorU32(template.Problem is null ? EditorPalette.Green : EditorPalette.Warning),
            EditorWidgets.FitLabel(template.Problem ?? Tags(template), room));
        if (selected || ImGui.IsItemFocused())
            draw.AddRect(min, max, ImGui.GetColorU32(selected ? ImGuiCol.CheckMark : ImGuiCol.NavCursor), rounding, ImDrawFlags.None, 2 * scale);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip($"{template.Manifest.Name}\n{template.Folder}");
        return clicked;
    }

    private static string Tags(ProjectTemplate template) =>
        string.Join(" · ", (template.Manifest.Tags ?? []).Prepend(template.Manifest.Web ? "Web player" : "Desktop only"));

    /// <summary>The whole description of the chosen template; a card has room for two lines of it.</summary>
    public void DrawSelected()
    {
        if (Selected is not { } template) return;
        ImGui.PushFont(EditorFonts.Semibold);
        ImGui.TextWrapped(template.Manifest.Name);
        ImGui.PopFont();
        if (template.Manifest.Description.Length > 0) EditorWidgets.EmptyState(template.Manifest.Description);
        EditorWidgets.EmptyState(Tags(template));
        if (template.Problem is { } problem) EditorWidgets.ErrorText(problem);
    }
}
