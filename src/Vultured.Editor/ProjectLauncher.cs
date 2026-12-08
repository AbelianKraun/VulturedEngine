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
        if (create)
        {
            EditorWidgets.TextProperty("Name", ref _name, 128, width: 108);
            EditorWidgets.PropertyValue("Template", 108);
            if (EditorWidgets.BeginCombo("##template", _demo ? "Starter 3D" : "Empty scene"))
            {
                if (EditorWidgets.SelectionRow("Starter 3D", _demo)) _demo = true;
                if (EditorWidgets.SelectionRow("Empty scene", !_demo)) _demo = false;
                ImGui.EndCombo();
            }
        }
        if (EditorWidgets.TextProperty(create ? "Location" : "Project folder", ref _folder, 2048, width: 108)) _directories = null;
        if (EditorWidgets.Toolbar(EditorIcon.Folder, _directories is null ? "Browse folders" : "Hide folders"))
        {
            if (_directories is null) Browse(_folder);
            else _directories = null;
        }
        if (_directories is { } directories && ImGui.BeginListBox("##folders", new(-1, ImGui.GetTextLineHeightWithSpacing() * 6)))
        {
            if (EditorWidgets.SelectionRow(EditorWidgets.Label(EditorIcon.ChevronUp, "..")) &&
                Directory.GetParent(_folder) is { } parent) Browse(parent.FullName);
            foreach (var directory in directories)
                if (EditorWidgets.SelectionRow(EditorWidgets.Label(EditorIcon.Folder, Path.GetFileName(directory)))) Browse(directory);
            ImGui.EndListBox();
        }
        if (create && _name.Trim().Length > 0) ImGui.TextWrapped($"New folder: {Workspace.ProjectStem(_name)}");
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

internal sealed class ProjectLauncher(ApplicationOptions options, RecentProject[] recent, string? updateReady = null) : Application(options)
{
    private ProjectForm _form = new(false, Environment.CurrentDirectory);
    private bool _creating;
    private string _error = "";
    private int _selectedRecent = -1;
    private readonly PortableUpdatePanel? _updates = PortableUpdateInstaller.IsSupported ? new() : null;
    private string? _updateReady = updateReady;
    public Workspace? SelectedProject { get; private set; }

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
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(size);
        var width = MathF.Min(1120 * scale, size.X - 48 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(MathF.Max(20, (size.X - width) / 2), 36 * scale));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, EditorPalette.Color(palette.Chrome));
        ImGui.Begin("##projectLauncher", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings);
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();
        ImGui.PushFont(EditorFonts.Heading);
        ImGui.TextUnformatted("Vultured Editor");
        ImGui.PopFont();
        if (_updates?.Draw() == true)
        {
            ImGui.End();
            Window.Close();
            return;
        }
        ImGui.Dummy(new Vector2(0, 12 * scale));
        var height = MathF.Min(ImGui.GetContentRegionAvail().Y, 460 * scale);
        ImGui.BeginDisabled(_updates?.Installing == true);
        if (ImGui.BeginChild("Recent projects", new Vector2(width * .46f, height), ImGuiChildFlags.Borders))
        {
            DrawRecent();
        }
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("Project setup", new Vector2(0, height), ImGuiChildFlags.Borders))
        {
            if (ImGui.BeginTabBar("Project actions"))
            {
                if (EditorWidgets.Tab("Open folder"))
                {
                    ChangeMode(false);
                    ImGui.EndTabItem();
                }
                if (EditorWidgets.Tab("New project"))
                {
                    ChangeMode(true);
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }
            ImGui.Dummy(new Vector2(0, 6 * scale));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, EditorStyle.Padding(EditorDensity.Form, ImGui.GetFontSize()));
            if (_form.Draw() is { } project) Select(project);
            ImGui.PopStyleVar();
            if (_error.Length > 0)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, EditorPalette.Red);
                ImGui.TextWrapped(_error);
                ImGui.PopStyleColor();
            }
        }
        ImGui.EndChild();
        ImGui.EndDisabled();
        ImGui.End();

        void ChangeMode(bool create)
        {
            if (_creating == create) return;
            _creating = create;
            _form = new(create, Environment.CurrentDirectory);
            _error = "";
        }
    }

    private void DrawRecent()
    {
        EditorWidgets.Section(EditorIcon.Clock, "Recent projects");
        if (recent.Length == 0)
        {
            ImGui.TextDisabled("Opened projects will appear here.");
            return;
        }

        var scale = EditorStyle.Scale;
        var height = Math.Clamp(ImGui.GetContentRegionAvail().Y - 34 * scale, 1, 48 * scale * recent.Length);
        if (ImGui.BeginChild("##recents", new Vector2(0, height)))
        {
            for (var index = 0; index < recent.Length; index++)
            {
                var entry = recent[index];
                ImGui.PushID(index);
                var date = entry.LastOpened?.ToLocalTime().ToString("d") ?? "";
                var clicked = EditorWidgets.RecentRow(entry.Name, entry.Folder, date, index == _selectedRecent);
                var focused = ImGui.IsItemFocused();
                if (clicked || focused) _selectedRecent = index;
                if ((clicked && (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) ||
                    !ImGui.IsMouseReleased(ImGuiMouseButton.Left))) ||
                    (focused && ImGui.IsKeyPressed(ImGuiKey.Enter, false)))
                    OpenRecent(entry);
                ImGui.PopID();
            }
        }
        ImGui.EndChild();

        if (EditorWidgets.Toolbar(EditorIcon.Folder, "Open selected", EditorTone.Primary, enabled: _selectedRecent >= 0))
            OpenRecent(recent[_selectedRecent]);
    }

    private void OpenRecent(RecentProject entry)
    {
        try { Select(ProjectForm.Open(entry.Folder)); }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or JsonException)
        {
            _error = error.Message;
        }
    }

    private void Select(Workspace project)
    {
        SelectedProject = project;
        Window.Close();
    }
}
