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

/// <param name="picker">The templates to create from, or null to open a project.</param>
internal sealed class ProjectForm(TemplatePicker? picker, string location)
{
    /// <summary>The width from which the cards and the fields sit side by side, before the interface scale.</summary>
    private const float SideBySide = 640;

    private readonly bool create = picker is not null;
    public bool Creates => create;
    private string _name = "My App";
    private string _error = "";
    private string _folder = location;
    private string[]? _directories;

    private bool _focus = true;

    /// <summary>Ends what the form still does, when it goes away.</summary>
    public void Close() => picker?.Close();

    /// <summary>Whether the user pressed Cancel.</summary>
    public bool Cancelled { get; private set; }

    /// <param name="height">Room for the cards beside the fields; 0 takes what is left of the window.</param>
    /// <param name="cancel">Offers Cancel next to the button that opens the project.</param>
    public Workspace? Draw(float height = 0, bool cancel = false)
    {
        if (picker is null) return DrawFields(cancel);
        var scale = EditorStyle.Scale;
        var available = ImGui.GetContentRegionAvail();
        if (available.X < SideBySide * scale)
        {
            picker.Draw(new(0, 260 * scale));
            return DrawFields(cancel);
        }
        var fields = Math.Clamp(available.X * .36f, 260 * scale, 380 * scale);
        picker.Draw(new(available.X - fields - 16 * scale, height));
        ImGui.SameLine(0, 16 * scale);
        ImGui.BeginGroup();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + fields);
        if (ImGui.BeginChild("##projectFields", new Vector2(fields, height)))
        {
            picker.DrawSelected();
            var project = DrawFields(cancel);
            ImGui.EndChild();
            ImGui.PopTextWrapPos();
            ImGui.EndGroup();
            return project;
        }
        ImGui.EndChild();
        ImGui.PopTextWrapPos();
        ImGui.EndGroup();
        return null;
    }

    private Workspace? DrawFields(bool cancel)
    {
        var scale = EditorStyle.Scale;
        var enter = false;
        if (create)
        {
            FieldLabel("Project name");
            if (_focus) ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(-1);
            enter = EditorWidgets.InputText("##name", ref _name, 128,
                ImGuiInputTextFlags.AutoSelectAll | ImGuiInputTextFlags.EnterReturnsTrue);
            if (ImGui.IsItemEdited()) _error = "";
        }
        FieldLabel(create ? "Location" : "Project folder or .vulturedproj file");
        if (!create && _focus) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-(EditorWidgets.RowHeight * scale + ImGui.GetStyle().ItemSpacing.X));
        enter |= EditorWidgets.InputText("##folder", ref _folder, 2048,
            ImGuiInputTextFlags.AutoSelectAll | ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.IsItemEdited())
        {
            _error = "";
            _directories = null;
        }
        ImGui.SameLine();
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (ImGui.GetFrameHeight() - EditorWidgets.RowHeight * scale) / 2);
        if (EditorWidgets.IconButton(EditorIcon.FolderOpen, _directories is null ? "Browse folders" : "Hide folders"))
        {
            if (_directories is null) Browse(_folder);
            else _directories = null;
        }
        if (_directories is { } directories && ImGui.BeginListBox("##folders", new(-1, ImGui.GetTextLineHeightWithSpacing() * 6)))
        {
            if (Directory.GetParent(_folder) is { } parent &&
                EditorWidgets.SelectionRow(EditorWidgets.Label(EditorIcon.ArrowUp, "Parent folder"))) Browse(parent.FullName);
            foreach (var directory in directories)
                if (EditorWidgets.SelectionRow(EditorWidgets.Label(EditorIcon.Folder, Path.GetFileName(directory)))) Browse(directory);
            ImGui.EndListBox();
        }
        var ready = !string.IsNullOrWhiteSpace(_folder) && (!create || !string.IsNullOrWhiteSpace(_name) && picker?.Selected is { Problem: null });
        if (create && ready)
        {
            var destination = Path.Combine(CleanPath(_folder), Workspace.ProjectStem(_name));
            EditorWidgets.EmptyState($"Creates {destination}");
        }
        // Creating opens the project, and opening it compiles its scripts.
        if (picker?.Selected?.Checkout is { } checkout)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, EditorPalette.Warning);
            EditorWidgets.WrappedText(checkout.Source.Notice);
            ImGui.PopStyleColor();
        }
        if (_error.Length > 0) EditorWidgets.ErrorText(_error);
        ImGui.Dummy(new Vector2(0, 4 * scale));
        var submit = EditorWidgets.Dialog(create ? "Create project" : "Open project", EditorTone.Primary, ready);
        if (cancel)
        {
            ImGui.SameLine();
            Cancelled = EditorWidgets.CancelDialog();
        }
        submit |= enter && !_focus && ready;
        _focus = false;
        return submit ? Submit(_folder, out _error, create ? _name : null, picker?.Selected?.Folder) : null;
    }

    private static string CleanPath(string path) => path.Trim().Trim('"');

    internal static Workspace? Submit(string path, out string error, string? newProjectName = null, string? template = null)
    {
        error = "";
        try
        {
            var folder = Path.GetFullPath(CleanPath(path));
            if (newProjectName is not null)
            {
                var name = newProjectName.Trim();
                ArgumentException.ThrowIfNullOrWhiteSpace(name);
                var project = new Workspace(Path.Combine(folder, Workspace.ProjectStem(name)));
                if (Directory.Exists(project.PathOnDisk) && Directory.EnumerateFileSystemEntries(project.PathOnDisk).Any())
                    throw new IOException("Choose a name and location that give a new or empty project folder.");
                return Open(ProjectTemplates.ForUser().Create(template ?? ProjectTemplates.Default, project.PathOnDisk, name).PathOnDisk);
            }
            if (folder.EndsWith(Workspace.ProjectExtension, StringComparison.OrdinalIgnoreCase) && File.Exists(folder))
                folder = Path.GetDirectoryName(folder)!;
            return Open(folder);
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or ArgumentException or
            UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            error = failure.Message;
            return null;
        }
    }

    private static void FieldLabel(string label)
    {
        ImGui.Dummy(new Vector2(0, 2 * EditorStyle.Scale));
        EditorWidgets.ColoredText(EditorPalette.Muted, label);
    }

    private void Browse(string folder)
    {
        try
        {
            var full = Path.GetFullPath(CleanPath(folder));
            if (File.Exists(full)) full = Path.GetDirectoryName(full)!;
            _directories = Directory.GetDirectories(full).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            _folder = full;
            _error = "";
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            _error = error.Message;
        }
    }

    private static Workspace Open(string folder)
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

    private RecentProject[] _recent = [];
    private bool[] _missing = [];
    private Panel _panel;
    private ProjectForm? _form;
    private TemplatePreviews? _previews;
    private string _filter = "";
    private string _error = "";
    private readonly PortableUpdatePanel? _updates = PortableUpdateInstaller.IsSupported ? new() : null;
    private string? _updateReady = updateReady;
    private readonly CancellationTokenSource _closing = new();
    public Workspace? SelectedProject { get; private set; }

    protected override void OnUnload() => _closing.Cancel();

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
        var palette = EditorPalette.For(EditorTheme.Vultured);
        EditorStyle.Apply(palette);
        // The content fills the window; the update status bar, when there is one, is a strip fixed along the bottom.
        var statusBar = _updates is null ? 0 : PortableUpdatePanel.Height;
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(new Vector2(size.X, size.Y - statusBar));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(size.X < 720 * scale ? 14 : 26) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, EditorPalette.Color(palette.Chrome));
        ImGui.Begin("##projectLauncher", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings);
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();
        ImGui.BeginDisabled(_updates?.Installing == true);
        DrawHeader();
        ImGui.Dummy(new Vector2(0, 10 * scale));
        var available = ImGui.GetContentRegionAvail();
        var setup = _panel != Panel.None;
        // The template cards need the room of the recent projects.
        var split = _panel == Panel.Open && available.X >= 720 * scale;
        var listWidth = split ? available.X - Math.Clamp(available.X * .4f, 340 * scale, 468 * scale) - 16 * scale : 0;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16) * scale);
        if (!setup || split)
        {
            if (ImGui.BeginChild("Recent projects", new Vector2(listWidth, 0), ImGuiChildFlags.Borders)) DrawRecent();
            ImGui.EndChild();
        }
        if (setup)
        {
            if (split) ImGui.SameLine(0, 16 * scale);
            if (ImGui.BeginChild("Project setup", Vector2.Zero, ImGuiChildFlags.Borders)) DrawPanel();
            ImGui.EndChild();
        }
        ImGui.PopStyleVar();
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
        var width = ImGui.GetContentRegionAvail().X;
        var left = ImGui.GetCursorPosX();
        var top = ImGui.GetCursorPosY();
        EditorWidgets.BrandMark(42);
        ImGui.SameLine(0, 12 * scale);
        ImGui.SetCursorPosY(top + 9 * scale);
        ImGui.PushFont(EditorFonts.Heading);
        ImGui.TextUnformatted("Vultured Editor");
        ImGui.PopFont();

        var open = EditorWidgets.Label(EditorIcon.FolderOpen, "Open folder");
        var create = EditorWidgets.Label(EditorIcon.Plus, "New project");
        ImGui.PushFont(EditorFonts.Semibold);
        var buttons = MathF.Max(104 * scale, ImGui.CalcTextSize(open).X + 16 * scale) +
            MathF.Max(104 * scale, ImGui.CalcTextSize(create).X + 16 * scale) + 8 * scale;
        ImGui.PopFont();
        var inline = width > buttons + 260 * scale;
        if (inline)
        {
            ImGui.SameLine(left + width - buttons);
            ImGui.SetCursorPosY(top + 5 * scale);
        }
        else ImGui.Spacing();
        if (EditorWidgets.Dialog(open)) Show(_panel == Panel.Open ? Panel.None : Panel.Open);
        if (width >= buttons)
        {
            ImGui.SameLine(0, 8 * scale);
            if (inline) ImGui.SetCursorPosY(top + 5 * scale);
        }
        if (EditorWidgets.Dialog(create, EditorTone.Primary)) Show(_panel == Panel.Create ? Panel.None : Panel.Create);
    }

    private void DrawRecent()
    {
        var scale = EditorStyle.Scale;
        var width = ImGui.GetContentRegionAvail().X;
        var start = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        ImGui.PushFont(EditorFonts.Semibold);
        ImGui.TextUnformatted(EditorWidgets.Label(EditorIcon.Clock, "Recent projects"));
        ImGui.PopFont();
        if (_recent.Length == 0)
        {
            EditorWidgets.EmptyState("No recent projects. Create a project or open a folder with a .vulturedproj file.");
            return;
        }
        ImGui.SameLine();
        EditorWidgets.ColoredText(EditorPalette.Muted, _recent.Length.ToString());
        if (width >= 420 * scale) ImGui.SameLine(start + width - MathF.Min(360 * scale, width * .54f));
        if (ImGui.GetIO().KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.F, false)) ImGui.SetKeyboardFocusHere();
        if (EditorWidgets.Search("##filterRecent", "Find a project or folder", ref _filter, 256, out var enter))
            _error = "";
        if (_error.Length > 0) EditorWidgets.ErrorText(_error);
        ImGui.Spacing();
        ImGui.Separator();
        var matches = _recent.Count(MatchesFilter);
        var single = enter && matches == 1;
        string? forget = null;
        if (ImGui.BeginChild("##recents", Vector2.Zero))
        {
            for (var index = 0; index < _recent.Length; index++)
            {
                var entry = _recent[index];
                if (!MatchesFilter(entry)) continue;
                ImGui.PushID(index);
                var missing = _missing[index];
                var clicked = EditorWidgets.RecentRow(entry.Name, entry.Folder, When(entry.LastOpened), missing, out var remove);
                ImGui.PopID();
                if (remove) forget = entry.Folder;
                else if (clicked || single && !missing)
                {
                    OpenRecent(entry);
                    break;
                }
            }
            if (matches == 0)
            {
                ImGui.Spacing();
                EditorWidgets.EmptyState("No recent projects match your search.");
                if (EditorWidgets.Action("Clear search")) _filter = "";
            }
        }
        ImGui.EndChild();
        if (forget is not null)
        {
            try
            {
                store.Forget(forget);
                _error = "";
                Refresh();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _error = $"Could not update recent projects. {error.Message}";
            }
        }

        bool MatchesFilter(RecentProject entry) =>
            TextFilter.Matches(entry.Name, _filter) || TextFilter.Matches(entry.Folder, _filter);
    }

    private void DrawPanel()
    {
        var scale = EditorStyle.Scale;
        var create = _panel == Panel.Create;
        EditorWidgets.Section(create ? EditorIcon.Plus : EditorIcon.FolderOpen, create ? "New project" : "Open project", rightPadding: 30);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.X, "Back to recent projects") ||
            ImGui.IsKeyPressed(ImGuiKey.Escape, false) && !ImGui.GetIO().WantTextInput &&
            !ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel))
        {
            Show(Panel.None);
            return;
        }
        ImGui.Dummy(new Vector2(0, 2 * scale));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, EditorStyle.Padding(EditorDensity.Form, ImGui.GetFontSize()));
        if (_form?.Draw() is { } project) Select(project);
        ImGui.PopStyleVar();
    }

    private void Show(Panel panel)
    {
        if (_panel == panel) return;
        _panel = panel;
        _form?.Close();
        _form = panel == Panel.None ? null : new ProjectForm(panel == Panel.Open ? null
            : new TemplatePicker(ProjectTemplates.ForUser(), _previews ??= Own(new TemplatePreviews(Device, Ui)), _closing.Token), DefaultLocation(panel == Panel.Create));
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
        if (ProjectForm.Submit(entry.Folder, out var error) is { } project) Select(project);
        else _error = $"{entry.Name} — {error}";
    }

    private void Select(Workspace project)
    {
        SelectedProject = project;
        Window.Close();
    }
}
