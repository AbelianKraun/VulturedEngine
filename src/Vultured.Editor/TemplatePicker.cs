using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>The template cards of the New project form, with a row to add a zipped template and the list of Git repositories.</summary>
/// <param name="closing">Stops a repository that is being read when the window closes.</param>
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

    private readonly CancellationToken _closing;
    private TemplateCheckout[] _sources = [];
    private bool _showSources;
    private string _address = "";
    private string _reference = "";
    private string _folder = "";
    private Task<TemplateCheckout>? _reading;
    private string _readingAddress = "";
    private CancellationTokenSource? _cancelReading;
    /// <summary>The template that was chosen when a new repository began to be read, or null while one is read again.</summary>
    private string? _before;
    private bool _added;

    public TemplatePicker(ProjectTemplates store, TemplatePreviews previews, CancellationToken closing)
    {
        (_store, _previews, _closing) = (store, previews, closing);
        Refresh(ProjectTemplates.Default);
    }

    public ProjectTemplate? Selected { get; private set; }

    private void Refresh(string? select)
    {
        _templates = _store.List();
        _sources = _store.Sources.List();
        Selected = _templates.FirstOrDefault(template => template.Id == select) ?? _templates.FirstOrDefault();
        _previews.Load(_templates);
    }

    /// <summary>Draws the cards in as many columns as <paramref name="size"/> holds, scrolling when they are taller.</summary>
    public void Draw(Vector2 size)
    {
        var scale = EditorStyle.Scale;
        FinishReading();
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
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.GitBranch, _showSources ? "Hide the Git repositories" : "Templates from Git repositories")) _showSources = !_showSources;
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
        if (_showSources) DrawSources(scale);
        if (_error.Length > 0) EditorWidgets.ErrorText(_error);
    }

    private void DrawSources(float scale)
    {
        ImGui.BeginDisabled(_reading is not null);
        foreach (var checkout in _sources)
        {
            ImGui.PushID(checkout.Id);
            var end = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
            var buttons = 2 * EditorWidgets.RowHeight * scale + ImGui.GetStyle().ItemSpacing.X;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(EditorWidgets.FitLabel(checkout.Source.Address, ImGui.GetContentRegionAvail().X - buttons - 8 * scale, keepEnd: true));
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(checkout.Source.Address);
            ImGui.SameLine(end - buttons);
            if (EditorWidgets.IconButton(EditorIcon.RotateCw, "Read this repository again")) Read(checkout.Source);
            ImGui.SameLine();
            if (EditorWidgets.IconButton(EditorIcon.X, "Forget this repository and delete its copy. Projects made from it stay."))
                Try(() =>
                {
                    _store.Sources.Remove(checkout.Id);
                    Refresh(Selected?.Id);
                });
            string?[] details = [checkout.Source.Reference, checkout.Source.Folder, checkout.Commit[..8], ProjectLauncher.When(checkout.Fetched)];
            EditorWidgets.EmptyState(string.Join(" · ", details.OfType<string>()));
            ImGui.PopID();
        }
        ImGui.SetNextItemWidth(-1);
        EditorWidgets.InputTextWithHint("##templateAddress", "https address or path of a Git repository", ref _address, 2048, ImGuiInputTextFlags.None);
        var width = (ImGui.GetContentRegionAvail().X - 112 * scale - 2 * ImGui.GetStyle().ItemSpacing.X) / 2;
        ImGui.SetNextItemWidth(width);
        EditorWidgets.InputTextWithHint("##templateReference", "Branch, tag or commit", ref _reference, 256, ImGuiInputTextFlags.None);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(width);
        EditorWidgets.InputTextWithHint("##templateFolder", "Subfolder", ref _folder, 1024, ImGuiInputTextFlags.None);
        ImGui.SameLine();
        if (EditorWidgets.Dialog("Add##source", enabled: _address.Trim().Length > 0 && _reading is null))
            Try(() => Read(TemplateSource.At(_address, _reference, _folder), added: true));
        ImGui.EndDisabled();
        if (_reading is null) return;
        EditorWidgets.EmptyState($"Reading {_readingAddress}…");
        if (EditorWidgets.Action("Cancel##source")) _cancelReading!.Cancel();
    }

    /// <summary>Stops a repository that is being read, for a form that closes.</summary>
    public void Close()
    {
        if (_reading is null) return;
        _reading = null;
        // The task may still look at the token, and there is nothing else to dispose of.
        _cancelReading!.Cancel();
    }

    private void Read(TemplateSource source, bool added = false)
    {
        _error = "";
        (_added, _before) = (added, Selected?.Id);
        _readingAddress = source.Address;
        _cancelReading = CancellationTokenSource.CreateLinkedTokenSource(_closing);
        var token = _cancelReading.Token;
        _reading = Task.Run(() => _store.Sources.Fetch(source, token), token);
    }

    private void FinishReading()
    {
        if (_reading is not { IsCompleted: true } done) return;
        _reading = null;
        _cancelReading!.Dispose();
        if (done.IsCanceled) return;
        Try(() =>
        {
            var id = done.GetAwaiter().GetResult().Id;
            // The user may have chosen another card meanwhile.
            Refresh(Chosen(id, _added, _before, Selected?.Id));
            if (_added) _address = _reference = _folder = "";
        });
    }

    /// <summary>The card to select once a repository has been read.</summary>
    internal static string? Chosen(string read, bool added, string? before, string? now) => added && before == now ? read : now;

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
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip($"{template.Manifest.Name}\n{template.Checkout?.Source.Address ?? template.Folder}");
        return clicked;
    }

    private static string Tags(ProjectTemplate template) =>
        (template.Checkout is null ? "" : "Git · ") + string.Join(" · ", (template.Manifest.Tags ?? []).Prepend(template.Manifest.Web ? "Web player" : "Desktop only"));

    /// <summary>The whole description of the chosen template; a card has room for two lines of it.</summary>
    public void DrawSelected()
    {
        if (Selected is not { } template) return;
        ImGui.PushFont(EditorFonts.Semibold);
        EditorWidgets.WrappedText(template.Manifest.Name);
        ImGui.PopFont();
        if (template.Manifest.Description.Length > 0) EditorWidgets.EmptyState(template.Manifest.Description);
        EditorWidgets.EmptyState(Tags(template));
        if (template.Checkout is { } checkout) EditorWidgets.EmptyState($"Commit {checkout.Commit[..8]}, read {ProjectLauncher.When(checkout.Fetched).ToLowerInvariant()}");
        if (template.Problem is { } problem) EditorWidgets.ErrorText(problem);
    }
}
