using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private const string ProblemsWindow = "Problems";

    private readonly ProblemList _problems = new();
    private readonly ProblemFile _problemFile;
    private readonly PlayProblems _playProblems;
    private bool _problemsOpen;
    private bool _focusProblems;
    private bool _problemErrors = true;
    private bool _problemWarnings = true;
    private string _problemSearch = "";
    private Problem[] _problemItems = [];
    private long _problemVersion = -1;
    private object? _expandedProblem;

    /// <summary>A line of the list, with what is costly to work out on every frame.</summary>
    private sealed record ProblemRow(Problem Problem, object Identity, string Text, string Place);
    private (long Version, bool Errors, bool Warnings, string Search) _problemView = (-1, false, false, "");
    private (ProblemSource Source, ProblemRow[] Rows)[] _problemGroups = [];

    // The file follows the list, and the list takes over what the command line or a player run writes to the file.
    private long _savedProblems;
    private DateTime _problemStamp;
    private double _nextProblemSync;

    private Task<Problem[]>? _projectScan;
    private bool _scanProject;
    private ScriptChangeWatcher? _sceneWatcher;
    /// <summary>The behaviours of the last compile, or null while the scripts do not compile or have not been compiled.</summary>
    private string[]? _compiledTypes;

    /// <summary>Shows what the last session left until the first compile and check replace it. Validation messages were about that session.</summary>
    private void OpenProblemFile()
    {
        _problems.Load(_problemFile.Read().Where(problem => problem.Origin != ProblemOrigin.Renderer));
        _problems.ForgetEdited(_project);
    }

    private void ShowProblems() => _problemsOpen = _focusProblems = true;

    /// <summary>Compiles the scripts for the editor and lists what the compiler says.</summary>
    private async Task<ScriptArtifact> CompileScripts(bool force = false)
    {
        try
        {
            var artifact = await _sources.CompileForEditor(_shutdown.Token, force);
            _problems.Replace(ProblemOrigin.Compile, artifact.Problems);
            _problems.ForgetEdited(_project);
            return artifact;
        }
        catch (ScriptCompileException error)
        {
            _problems.Replace(ProblemOrigin.Compile, error.Problems);
            throw;
        }
    }

    /// <summary>Compiles in the background, or forgets the last compile's problems when the project has no scripts left.</summary>
    private void CheckScripts(bool force = false)
    {
        if (_scriptFiles.Length > 0) StartScriptCompile(force);
        else _problems.Replace(ProblemOrigin.Compile, []);
    }

    /// <summary>As <see cref="CompileScripts"/>, but a failure says that it stops Play.</summary>
    private async Task<ScriptArtifact> CompileForPlay()
    {
        try { return await CompileScripts(); }
        catch (ScriptCompileException error)
        {
            Log.Error(error.Message);
            // From the compile thread: the panel opens in the next frame.
            ShowProblems();
            var count = error.Problems.Count(problem => problem.BlocksPlay);
            throw new InvalidOperationException($"Play is blocked by {(count == 1 ? "1 script error" : $"{count} script errors")}. See Problems.");
        }
    }

    private void ImportAssets() => _problems.Replace(ProblemOrigin.Import, ProjectScan.Import(_assets));

    private void UpdateProblems()
    {
        _playProblems.Collect();
        if (_sceneWatcher?.TakeReady() == true) _scanProject = true;
        if (_shaderWatcher?.TakeReady() == true) _scanProject = true;
        if (_projectScan is { IsCompleted: true } finished)
        {
            _projectScan = null;
            Try(() => _problems.ReplaceScan(finished.GetAwaiter().GetResult()));
        }
        if (_scanProject && _projectScan is null && _play is null && _scriptJob is null)
        {
            _scanProject = false;
            var types = _scriptFiles.Length == 0 ? [] : _compiledTypes;
            var logic = KnownLogicTypes;
            _projectScan = Task.Run(() => ProjectScan.Run(_project, types, logic), _shutdown.Token);
        }
        if (Time.Total < _nextProblemSync) return;
        _nextProblemSync = Time.Total + .5;
        SyncProblemFile();
    }

    private void SyncProblemFile()
    {
        try
        {
            var version = _problems.Version;
            if (version != _savedProblems)
            {
                _problemFile.Write(_problems.Items());
                _savedProblems = version;
            }
            else if (_problemFile.Stamp != _problemStamp)
            {
                _problems.Load(_problemFile.Read());
                _savedProblems = _problems.Version;
            }
            _problemStamp = _problemFile.Stamp;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Another process has the file open; the next sync tries again.
        }
    }

    private void CloseProblems()
    {
        _sceneWatcher?.Dispose();
        _shaderWatcher?.Dispose();
        _playProblems.Collect();
        _playProblems.Dispose();
        _savedProblems = -1;
        SyncProblemFile();
    }

    private Problem[] ProblemItems()
    {
        var version = _problems.Version;
        if (version != _problemVersion) (_problemItems, _problemVersion) = (_problems.Items(), version);
        return _problemItems;
    }

    /// <summary>The counts for the status bar. Only a problem in a scene that Play would start blocks it.</summary>
    private ProblemCounts CountProblems()
    {
        var scenes = AdditiveSceneFiles().Select(file => file.Name).Append(_sceneName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ProblemList.Count(ProblemItems(), scenes);
    }

    private void DrawProblemStatus()
    {
        var counts = CountProblems();
        var total = counts.Errors + counts.Warnings;
        var label = total == 0 ? "No problems" : $"{total} {(total == 1 ? "problem" : "problems")}{(counts.Blocking > 0 ? ", Play blocked" : "")}";
        var tooltip = total == 0 ? "Open Problems" : $"{counts.Errors} errors, {counts.Warnings} warnings"
            + (counts.Blocking > 0 ? $"\n{counts.Blocking} of them stop Play from starting" : "");
        if (!EditorWidgets.TextButton(EditorWidgets.Label(EditorIcon.List, label) + "###problems",
                counts.Errors > 0 ? Error : counts.Warnings > 0 ? Warning : Muted, tooltip)) return;
        if (_problemsOpen) _problemsOpen = false;
        else ShowProblems();
    }

    private void DrawProblems()
    {
        if (!_problemsOpen) return;
        if (_assetsDockId != 0) ImGui.SetNextWindowDockID(_assetsDockId, ImGuiCond.FirstUseEver);
        else ImGui.SetNextWindowSize(new Vector2(720, 260) * Scale, ImGuiCond.FirstUseEver);
        if (_focusProblems)
        {
            ImGui.SetNextWindowFocus();
            _focusProblems = false;
        }
        if (EditorWidgets.BeginPanel(ProblemsWindow, ref _problemsOpen))
        {
            DrawProblemToolbar();
            ImGui.Separator();
            ImGui.BeginChild("##problemRows");
            var items = ProblemItems();
            var view = (_problemVersion, _problemErrors, _problemWarnings, _problemSearch);
            if (view != _problemView)
            {
                _problemView = view;
                _problemGroups = [.. items.Where(Shows).GroupBy(problem => problem.Source).Select(group => (group.Key, group.Select(Row).ToArray()))];
            }
            if (_problemGroups.Length == 0)
                EditorWidgets.EmptyState(items.Length == 0 ? "No problems found." : "No problems match these filters.");
            foreach (var (source, rows) in _problemGroups)
            {
                ImGui.SetNextItemOpen(true, ImGuiCond.Once);
                if (!EditorWidgets.TreeSection(Icon(source), $"{Title(source)} ({rows.Length})###{source}")) continue;
                // The open row is higher than the others.
                var open = _expandedProblem is null ? -1 : Array.FindIndex(rows, row => row.Identity.Equals(_expandedProblem));
                EditorWidgets.VisibleRows(open < 0 ? rows.Length : open, -1, index => DrawProblem(rows[index], expanded: false));
                if (open >= 0)
                {
                    DrawProblem(rows[open], expanded: true);
                    EditorWidgets.VisibleRows(rows.Length - open - 1, -1, index => DrawProblem(rows[open + 1 + index], expanded: false));
                }
                ImGui.TreePop();
            }
            ImGui.EndChild();
        }
        EditorWidgets.EndPanel();

        bool Shows(Problem problem) => (problem.Level >= LogLevel.Error ? _problemErrors : _problemWarnings)
            && (TextFilter.Matches(problem.Message, _problemSearch) || TextFilter.Matches(problem.Place, _problemSearch)
                || TextFilter.Matches(problem.Code ?? "", _problemSearch));

        static ProblemRow Row(Problem problem) => new(problem, problem.Identity, DisplayName((problem.Code is null ? "" : problem.Code + "  ")
            + problem.Message.Split('\n')[0].TrimEnd('\r') + (problem.Count > 1 ? $"  ({problem.Count})" : "") + (problem.BlocksPlay ? "  (blocks Play)" : "")), DisplayName(problem.Place));

        static string Title(ProblemSource source) => source switch
        {
            ProblemSource.Play => "Play",
            ProblemSource.Reported => "Reported by scripts",
            ProblemSource.References => "Missing references",
            _ => source.ToString(),
        };

        static EditorIcon Icon(ProblemSource source) => source switch
        {
            ProblemSource.Scripts or ProblemSource.Shaders => EditorIcon.FileCode,
            ProblemSource.Play => EditorIcon.Play,
            ProblemSource.References => EditorIcon.Link,
            ProblemSource.Scenes => EditorIcon.Box,
            ProblemSource.Assets => EditorIcon.Package,
            _ => EditorIcon.TriangleAlert,
        };
    }

    private void DrawProblemToolbar()
    {
        var counts = ProblemList.Count(ProblemItems());
        EditorWidgets.Toggle($"Errors {counts.Errors}###problemErrors", ref _problemErrors);
        ImGui.SameLine();
        EditorWidgets.Toggle($"Warnings {counts.Warnings}###problemWarnings", ref _problemWarnings);
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.RotateCw, "Check again", enabled: _play is null && _scriptJob is null && _projectScan is null))
            Try(() =>
            {
                ImportAssets();
                _scanProject = true;
                CheckScripts(force: true);
            });
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Trash2, "Clear")) _problems.RemoveAll(_ => true);
        if (ImGui.GetContentRegionAvail().X >= 700 * Scale) ImGui.SameLine();
        EditorWidgets.Search("##problemSearch", "Search problems", ref _problemSearch, 256);
    }

    private void DrawProblem(ProblemRow row, bool expanded)
    {
        var (problem, identity, text, place) = row;
        ImGui.PushID(identity.GetHashCode());
        var width = ImGui.GetContentRegionAvail().X;
        var placeWidth = MathF.Min(ImGui.CalcTextSize(place).X, width * .45f);
        ImGui.PushStyleColor(ImGuiCol.Text, problem.Level >= LogLevel.Error ? Error : Warning);
        var label = EditorWidgets.FitLabel(EditorWidgets.Label(problem.Level >= LogLevel.Error ? EditorIcon.CircleX : EditorIcon.TriangleAlert, text),
            width - placeWidth - 16 * Scale);
        var start = ImGui.GetCursorScreenPos();
        var clicked = EditorWidgets.SelectionRow(label + "###row", expanded);
        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(problem.Message);
        ImGui.GetWindowDrawList().AddText(start with { X = start.X + width - placeWidth },
            ImGui.GetColorU32(Muted), EditorWidgets.FitLabel(place, placeWidth + 1));
        if (EditorWidgets.BeginPopupContextItem())
        {
            if (ImGui.MenuItem("Open in code editor", "", false, problem.File is not null)) Try(() => OpenSource(problem.File!, problem.Line, problem.Column));
            if (ImGui.MenuItem("Select node", "", false, problem.NodeId is not null)) Try(() => SelectProblemNode(problem));
            if (ImGui.MenuItem("Copy message")) ImGui.SetClipboardText($"{problem.Place}: {problem.Message}".TrimStart(':', ' '));
            ImGui.EndPopup();
        }
        if (clicked)
        {
            _expandedProblem = identity;
            Try(() => OpenProblem(problem));
        }
        if (expanded)
        {
            ImGui.Indent();
            if (problem.Message.Contains('\n')) EditorWidgets.WrappedText(problem.Message);
            foreach (var (frame, index) in (problem.Frames ?? []).Select((frame, index) => (frame, index)))
                if (EditorWidgets.TextButton($"{DisplayName(frame.Method)}  {DisplayName(frame.File)}:{frame.Line}##{index}", Accent, "Open in the code editor"))
                    Try(() => OpenSource(frame.File, frame.Line));
            ImGui.Unindent();
        }
        ImGui.PopID();
    }

    /// <summary>Goes to the cause: the node a script reported, else the line of code, the node, the asset or the scene.</summary>
    private void OpenProblem(Problem problem)
    {
        if (problem.NodeId is not null && (problem.Source == ProblemSource.Reported || problem.File is null)) SelectProblemNode(problem);
        else if (problem.Asset is { } dialogue && ProjectAssets.IsDialogue(dialogue) && _assetFiles.Contains(dialogue)) OpenDialogue(dialogue, problem.Line);
        else if (problem.Asset is { } graph && ProjectAssets.IsGraph(graph) && _assetFiles.Contains(graph)) OpenLogic(graph);
        else if (problem.Asset is { } controller && ProjectAssets.IsAnimatorController(controller) && _assetFiles.Contains(controller))
        {
            // One that cannot be read does not open, so its inspector shows as well.
            SelectAsset(controller);
            OpenAnimator(controller);
        }
        else if (problem.File is { } file) OpenSource(file, problem.Line, problem.Column);
        else if (problem.Asset is { } asset)
        {
            _assetsOpen = true;
            OpenAssetFolder(ParentFolder(asset), reveal: true);
            SelectAsset(asset);
        }
        else if (problem.Scene is { } scene && _play is null) GoToScene(scene);
    }

    private void OpenSource(string file, int line, int column = 0)
    {
        var path = Path.GetFullPath(file, _project.PathOnDisk);
        if (!File.Exists(path)) throw new FileNotFoundException($"{file} was not found.");
        Report($"Opening {file}{(line > 0 ? $":{line}" : "")} in the code editor");
        ProjectIde.Open(_project, path, line, column);
    }

    private void SelectProblemNode(Problem problem)
    {
        var id = problem.NodeId!.Value;
        if (problem is { Scene: null, Asset: { } asset } && ProjectAssets.IsPrefab(asset) && _play is null) OpenPrefab(asset);
        if (FindNode() is null && _play is null && problem.Scene is { } scene) GoToScene(scene);
        if (_leavingPrefab is not null) return; // The user is asked about unsaved changes first.
        if (FindNode() is not { } node)
        {
            // A script may have made the node, or its scene is not open: the code that reported it is still there.
            if (problem.File is not { } file) throw new InvalidOperationException($"The node '{problem.Node}' is not in the open scene.");
            OpenSource(file, problem.Line, problem.Column);
            return;
        }
        _selection.Replace(id);
        FrameNodes([node]);

        Node? FindNode() => SceneEditing.Traverse(Scene.Root).FirstOrDefault(candidate => candidate.Id == id);
    }

    private CodeEditorSettings? _codeEditor;
    private string _codeCommand = "";

    private void DrawCodeEditorPreferences()
    {
        EditorWidgets.Section(EditorIcon.FileCode, "Code editor");
        if (_codeEditor is null)
        {
            _codeEditor = new();
            Try(() => _codeEditor = CodeEditorSettings.Read(CodeEditorSettings.UserPath));
            _codeCommand = _codeEditor.Command;
        }
        var kind = _codeEditor.Editor;
        if (EditorWidgets.BeginCombo("Open scripts with", CodeEditors.Label(kind)))
        {
            // Looked up while the list is open only: it starts Visual Studio's locator.
            _codeEditorPaths ??= Enum.GetValues<CodeEditorKind>().ToDictionary(item => item, CodeEditors.Find);
            foreach (var (item, path) in _codeEditorPaths)
            {
                var found = item == CodeEditorKind.Custom || path is not null;
                if (EditorWidgets.SelectionRow($"{CodeEditors.Label(item)}{(found ? "" : " (not found)")}##{item}", item == kind)) kind = item;
                if (path is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(path);
            }
            ImGui.EndCombo();
        }
        else _codeEditorPaths = null;
        if (kind == CodeEditorKind.Custom)
        {
            EditorWidgets.InputText("Command", ref _codeCommand, 1024);
            EditorWidgets.EmptyState("A program and its arguments. {file}, {line}, {column} and {project} are filled in.");
            if (kind == _codeEditor.Editor && _codeCommand != _codeEditor.Command
                && !EditorWidgets.Toolbar(EditorIcon.Check, "Apply command")) return;
        }
        var settings = new CodeEditorSettings(kind, _codeCommand);
        if (settings == _codeEditor) return;
        // Choosing Custom before typing a command only shows the field.
        if (kind != CodeEditorKind.Custom || _codeCommand.Trim().Length > 0) Try(() => settings.Save(CodeEditorSettings.UserPath));
        _codeEditor = settings;
    }

    private Dictionary<CodeEditorKind, string?>? _codeEditorPaths;
}
