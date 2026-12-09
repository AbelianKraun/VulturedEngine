using System.Numerics;
using System.Text.Json;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed record RecentProject(string Name, string Folder, DateTimeOffset? LastOpened = null);

internal sealed class RecentProjects(string file)
{
    public static RecentProjects ForUser() => new(Path.Combine(EditorLogFile.Folder, "recent-projects.json"));

    public RecentProject[] Read()
    {
        try
        {
            var entries = JsonSerializer.Deserialize<RecentProject?[]>(Workspace.Read(file), Workspace.Json) ?? [];
            return entries.OfType<RecentProject>().Where(entry => !string.IsNullOrWhiteSpace(entry.Name)
                && !string.IsNullOrWhiteSpace(entry.Folder) && Path.IsPathFullyQualified(entry.Folder)).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    public void Remember(Workspace project, ProjectSettings settings)
    {
        var directory = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(directory);
        using var locked = new Workspace(directory).Lock();
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        RecentProject[] entries = [new(settings.Name, project.PathOnDisk, DateTimeOffset.UtcNow),
            .. Read().Where(entry => !entry.Folder.Equals(project.PathOnDisk, comparison)).Take(11)];
        Workspace.Write(file, JsonSerializer.Serialize(entries, Workspace.Json));
    }

    /// <summary>Drops a folder from the list; the project on disk is untouched.</summary>
    public void Forget(string folder)
    {
        var directory = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(directory);
        using var locked = new Workspace(directory).Lock();
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        Workspace.Write(file, JsonSerializer.Serialize(Read().Where(entry => !entry.Folder.Equals(folder, comparison)).ToArray(), Workspace.Json));
    }
}

internal sealed class ProjectForm(bool create, string location)
{
    private string _name = "My App";
    private bool _demo = true;
    private string _error = "";
    private string _folder = location;
    private string[]? _directories;

    public Workspace? Draw()
    {
        var scale = EditorStyle.Scale;
        if (create)
        {
            FieldLabel("Name");
            ImGui.SetNextItemWidth(-1);
            EditorWidgets.InputText("##name", ref _name, 128);
            FieldLabel("Template");
            ImGui.SetNextItemWidth(-1);
            if (EditorWidgets.BeginCombo("##template", _demo ? "Starter 3D" : "Empty scene"))
            {
                if (EditorWidgets.SelectionRow("Starter 3D", _demo)) _demo = true;
                if (EditorWidgets.SelectionRow("Empty scene", !_demo)) _demo = false;
                ImGui.EndCombo();
            }
        }
        FieldLabel(create ? "Location" : "Project folder");
        ImGui.SetNextItemWidth(-(26 * scale + ImGui.GetStyle().ItemSpacing.X));
        if (EditorWidgets.InputText("##folder", ref _folder, 2048)) _directories = null;
        ImGui.SameLine();
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (ImGui.GetFrameHeight() - 26 * scale) / 2);
        if (EditorWidgets.IconButton(EditorIcon.Folder, _directories is null ? "Browse folders" : "Hide folders"))
        {
            if (_directories is null) Browse(_folder);
            else _directories = null;
        }
        if (_directories is { } directories && ImGui.BeginListBox("##folders", new(-1, ImGui.GetTextLineHeightWithSpacing() * 7)))
        {
            if (EditorWidgets.SelectionRow(EditorWidgets.Label(EditorIcon.ChevronUp, "..")) &&
                Directory.GetParent(_folder) is { } parent) Browse(parent.FullName);
            foreach (var directory in directories)
                if (EditorWidgets.SelectionRow(EditorWidgets.Label(EditorIcon.Folder, Path.GetFileName(directory)))) Browse(directory);
            ImGui.EndListBox();
        }
        if (create && _name.Trim().Length > 0)
            ImGui.TextColored(EditorPalette.Muted, EditorWidgets.FitLabel(
                $"Creates {Path.Combine(_folder.Trim(), Workspace.ProjectStem(_name))}", ImGui.GetContentRegionAvail().X));
        ImGui.Dummy(new Vector2(0, 4 * scale));
        if (EditorWidgets.Dialog(create ? "Create project" : "Open project", EditorTone.Primary))
        {
            try
            {
                var folder = Path.GetFullPath(_folder.Trim());
                if (!create) return Open(folder);
                var name = _name.Trim();
                ArgumentException.ThrowIfNullOrWhiteSpace(name);
                var project = new Workspace(Path.Combine(folder, Workspace.ProjectStem(name)));
                if (Directory.Exists(project.PathOnDisk) && Directory.EnumerateFileSystemEntries(project.PathOnDisk).Any())
                    throw new IOException("Choose a name and location that give a new or empty project folder.");
                project.Initialize(name, _demo);
                new ScriptSources(project).Create("Rotate");
                return Open(project.PathOnDisk);
            }
            catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or JsonException)
            {
                _error = error.Message;
            }
        }
        if (_error.Length > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, EditorPalette.Red);
            ImGui.TextWrapped(_error);
            ImGui.PopStyleColor();
        }
        return null;
    }

    private static void FieldLabel(string label)
    {
        ImGui.Dummy(new Vector2(0, 2 * EditorStyle.Scale));
        ImGui.TextColored(EditorPalette.Muted, label);
    }

    private void Browse(string folder)
    {
        try
        {
            var full = Path.GetFullPath(folder.Trim());
            _directories = Directory.GetDirectories(full).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            _folder = full;
            _error = "";
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            _error = error.Message;
        }
    }

    public static Workspace Open(string folder)
    {
        var project = new Workspace(folder);
        var settings = project.Settings;
        project.Load(settings.StartupScene);
        ProjectIde.Generate(project, refresh: true);
        return project;
    }
}

internal sealed class ProjectLauncher(ApplicationOptions options, RecentProjects store, string? updateReady = null) : Application(options)
{
    private enum Panel { None, Open, Create }

    private const float RowHeight = 48;
    private RecentProject[] _recent = store.Read();
    private bool[] _missing = [];
    private Panel _panel;
    private ProjectForm? _form;
    private string _filter = "";
    private string _error = "";
    private readonly PortableUpdatePanel? _updates = PortableUpdateInstaller.IsSupported ? new() : null;
    private string? _updateReady = updateReady;
    public Workspace? SelectedProject { get; private set; }

    protected override void OnLoad()
    {
        // The frame statistics belong to games and samples; the launcher is editor chrome.
        ShowStats = false;
        Refresh();
        if (_recent.Length == 0) Show(Panel.Create);
    }

    protected override void OnBeforeUpdate()
    {
        // Two render callbacks mean the launcher rendered once before taking over.
        if (_updateReady is { } nonce && Time.FrameCount >= 2)
        {
            PortableUpdateInstaller.SignalReady(nonce);
            _updateReady = null;
        }
        var size = ImGui.GetIO().DisplaySize;
        var scale = EditorStyle.Scale;
        var palette = EditorPalette.For(EditorTheme.Charcoal);
        EditorStyle.Apply(palette);
        // The content fills the window; the update status bar, when there is one, is a strip fixed along the bottom.
        var statusBar = _updates is null ? 0 : PortableUpdatePanel.Height;
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(new Vector2(size.X, size.Y - statusBar));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(24 * scale, 24 * scale));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, EditorPalette.Color(palette.Chrome));
        ImGui.Begin("##projectLauncher", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings);
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();
        DrawHeader();
        ImGui.Dummy(new Vector2(0, 14 * scale));
        var height = MathF.Max(ImGui.GetContentRegionAvail().Y, 120 * scale);
        ImGui.BeginDisabled(_updates?.Installing == true);
        var listWidth = _panel == Panel.None ? 0 : ImGui.GetContentRegionAvail().X * .58f;
        if (ImGui.BeginChild("Recent projects", new Vector2(listWidth, height), ImGuiChildFlags.Borders)) DrawRecent();
        ImGui.EndChild();
        if (_panel != Panel.None)
        {
            ImGui.SameLine();
            if (ImGui.BeginChild("Project setup", new Vector2(0, height), ImGuiChildFlags.Borders)) DrawPanel();
            ImGui.EndChild();
        }
        ImGui.EndDisabled();
        ImGui.End();
        if (_updates is null) return;

        ImGui.SetNextWindowPos(new Vector2(0, size.Y - statusBar));
        ImGui.SetNextWindowSize(new Vector2(size.X, statusBar));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(24 * scale, PortableUpdatePanel.Padding));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, EditorPalette.Color(palette.TabStrip));
        ImGui.Begin("##launcherStatus", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings);
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();
        var top = ImGui.GetWindowPos();
        ImGui.GetWindowDrawList().AddLine(top, top + new Vector2(size.X, 0), ImGui.GetColorU32(ImGuiCol.Border));
        var ready = _updates.Draw();
        ImGui.End();
        if (ready) Window.Close();
    }

    private void DrawHeader()
    {
        var scale = EditorStyle.Scale;
        var top = ImGui.GetCursorPosY();
        var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
        ImGui.PushFont(EditorFonts.Heading);
        ImGui.TextUnformatted("Vultured Editor");
        ImGui.PopFont();
        ImGui.TextColored(EditorPalette.Muted, "Open a recent project, or start a new one.");

        // Right-aligned actions on the title row.
        string create = EditorWidgets.Label(EditorIcon.Plus, "New project"), open = EditorWidgets.Label(EditorIcon.Folder, "Open folder");
        ImGui.PushFont(EditorFonts.Semibold);
        var buttons = ImGui.CalcTextSize(create).X + ImGui.CalcTextSize(open).X + 32 * scale + ImGui.GetStyle().ItemSpacing.X;
        ImGui.PopFont();
        var after = ImGui.GetCursorPos();
        ImGui.SetCursorPos(new Vector2(right - buttons, top + 6 * scale));
        if (EditorWidgets.Toolbar(EditorIcon.Folder, "Open folder")) Show(_panel == Panel.Open ? Panel.None : Panel.Open);
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Plus, "New project", EditorTone.Primary)) Show(_panel == Panel.Create ? Panel.None : Panel.Create);
        ImGui.SetCursorPos(after);
    }

    private void DrawRecent()
    {
        var scale = EditorStyle.Scale;
        EditorWidgets.Section(EditorIcon.Clock, "Recent projects");
        if (_recent.Length == 0)
        {
            ImGui.Dummy(new Vector2(0, 8 * scale));
            ImGui.TextColored(EditorPalette.Muted, "No projects yet. Create one, or open a folder that holds a Vultured project.");
            return;
        }
        if (_recent.Length > 4) EditorWidgets.Search("##filterRecent", "Filter by name or folder", ref _filter, 256);
        if (_error.Length > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, EditorPalette.Red);
            ImGui.TextWrapped(_error);
            ImGui.PopStyleColor();
        }

        string? forget = null;
        if (ImGui.BeginChild("##recents", Vector2.Zero))
        {
            var shown = 0;
            for (var index = 0; index < _recent.Length; index++)
            {
                var entry = _recent[index];
                if (_filter.Length > 0 && !entry.Name.Contains(_filter, StringComparison.OrdinalIgnoreCase) &&
                    !entry.Folder.Contains(_filter, StringComparison.OrdinalIgnoreCase)) continue;
                shown++;
                ImGui.PushID(index);
                var start = ImGui.GetCursorScreenPos();
                var rowWidth = ImGui.GetContentRegionAvail().X;
                var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(start, start + new Vector2(rowWidth, RowHeight * scale));
                var missing = _missing[index];
                var clicked = EditorWidgets.RecentRow(entry.Name, missing ? $"Folder not found: {entry.Folder}" : entry.Folder,
                    hovered ? "" : When(entry.LastOpened), selected: false, missing);
                if (missing && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort))
                    EditorWidgets.SetTooltip("The folder was moved or deleted. Remove it from the list, or open it from its new place.");
                var open = !missing && (clicked || (ImGui.IsItemFocused() && ImGui.IsKeyPressed(ImGuiKey.Enter, false)));
                if (hovered)
                {
                    // The remove button sits over the row's date. Put the cursor back where the row left it, without a
                    // spacer item: one would add a line of spacing and push the rows below down while the row is hovered.
                    var next = ImGui.GetCursorScreenPos();
                    ImGui.SetCursorScreenPos(start + new Vector2(rowWidth - 32 * scale, (RowHeight - 26) / 2 * scale));
                    if (EditorWidgets.IconButton(EditorIcon.CircleX, "Remove from list")) forget = entry.Folder;
                    ImGui.SetCursorScreenPos(next);
                }
                ImGui.PopID();
                if (open && forget is null)
                {
                    OpenRecent(entry);
                    break;
                }
            }
            if (shown == 0) ImGui.TextColored(EditorPalette.Muted, "No recent project matches the filter.");
        }
        ImGui.EndChild();
        if (forget is not null)
        {
            store.Forget(forget);
            Refresh();
        }
    }

    private void DrawPanel()
    {
        var scale = EditorStyle.Scale;
        var create = _panel == Panel.Create;
        EditorWidgets.Section(create ? EditorIcon.Plus : EditorIcon.Folder, create ? "New project" : "Open a project folder", rightPadding: 34);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.CircleX, "Close")) Show(Panel.None);
        if (!create) ImGui.TextColored(EditorPalette.Muted, "Pick the folder that holds the .vulturedproj file.");
        ImGui.Dummy(new Vector2(0, 2 * scale));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, EditorStyle.Padding(EditorDensity.Form, ImGui.GetFontSize()));
        if (_form?.Draw() is { } project) Select(project);
        ImGui.PopStyleVar();
    }

    private void Show(Panel panel)
    {
        if (_panel == panel) return;
        _panel = panel;
        _form = panel == Panel.None ? null : new ProjectForm(panel == Panel.Create, DefaultLocation(panel == Panel.Create));
    }

    /// <summary>Where new projects usually go: next to the last project opened, else the user's documents.</summary>
    private string DefaultLocation(bool create)
    {
        foreach (var (entry, missing) in _recent.Zip(_missing))
        {
            if (missing) continue;
            if (!create) return entry.Folder;
            if (Directory.GetParent(entry.Folder) is { } parent) return parent.FullName;
        }
        return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    private void Refresh()
    {
        _recent = store.Read();
        _missing = _recent.Select(entry => !Directory.Exists(entry.Folder)).ToArray();
    }

    internal static string When(DateTimeOffset? opened, DateTime? today = null)
    {
        if (opened is not { } value) return "";
        var local = value.ToLocalTime().Date;
        var days = ((today ?? DateTime.Today).Date - local).Days;
        return days switch
        {
            0 => "Today",
            1 => "Yesterday",
            > 1 and < 7 => $"{days} days ago",
            _ => local.ToString("d"),
        };
    }

    private void OpenRecent(RecentProject entry)
    {
        try { Select(ProjectForm.Open(entry.Folder)); }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or JsonException)
        {
            _error = $"{entry.Name}: {error.Message}";
        }
    }

    private void Select(Workspace project)
    {
        SelectedProject = project;
        Window.Close();
    }
}
