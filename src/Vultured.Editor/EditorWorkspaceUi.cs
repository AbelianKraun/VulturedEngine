using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private EditorPreferences _preferences = new();
    private bool _hierarchyOpen = true;
    private bool _inspectorOpen = true;
    private bool _assetsOpen = true;
    private bool _viewportOpen = true;
    private bool _focusViewport;
    private bool _focusInspector;
    private bool _focusPreferences;
    private bool _historyOpen = true;
    private bool _bakeOpen = true;
    private bool _profilerOpen;
    private readonly FrameDebugger _gpuDebugger = new();
    private readonly float[] _timingHistory = new float[180];
    private uint _inspectorDockId;
    private bool _preferencesOpen;
    /// <summary>The file of the preferences holds what could not be read, so it stays as it is.</summary>
    private bool _keepPreferences;
    private bool _resetDock;
    private int _historyStepLimit;
    private int _historyMemoryMiB;
    private EditorCommand? _captureShortcut;
    private string _shortcutQuery = "";
    private string? _shortcutConflict;
    private long _lastManagedBytes = GC.GetAllocatedBytesForCurrentThread();
    private long _managedBytesPerFrame;

    private string PreferencesPath => Path.Combine(_project.PathOnDisk, EditorPreferences.FileName);
    private string LayoutPath => Path.Combine(_project.PathOnDisk, EditorDock.LayoutFile);

    private void LoadEditorSettings()
    {
        try
        {
            _preferences = EditorPreferences.Open(PreferencesPath, out var problem);
            if (problem is not null) Report(problem, error: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _keepPreferences = true;
            // The layout has a file of its own, which must not be reset for this.
            _preferences = new() { LayoutVersion = EditorDock.LayoutVersion };
            Report($"Could not read the preferences, so changes to them are not saved: {error.Message}", error: true);
        }
        _hierarchyOpen = _preferences.HierarchyOpen;
        _inspectorOpen = _preferences.InspectorOpen;
        _assetsOpen = _preferences.AssetsOpen;
        _viewportOpen = _preferences.ViewportOpen;
        _historyOpen = _preferences.HistoryOpen;
        _bakeOpen = _preferences.BakeOpen;
        _consoleOpen = _preferences.ConsoleOpen;
        _problemsOpen = _preferences.ProblemsOpen;
        _testsOpen = _preferences.TestsOpen;
        _sessionsOpen = _preferences.SessionsOpen;
        _mixerOpen = _preferences.MixerOpen;
        _stringsOpen = _preferences.StringsOpen;
        _dialogueOpen = _preferences.DialogueOpen;
        _logicOpen = _preferences.LogicOpen;
        _profilerOpen = _preferences.ProfilerOpen;
        _frameDebuggerOpen = _preferences.FrameDebuggerOpen;
        _sourceControlOpen = _preferences.SourceControlOpen;
        _historyStepLimit = _preferences.HistoryStepLimit;
        _historyMemoryMiB = _preferences.HistoryMemoryMiB;
        LoadAutosavePreferences();
        ApplyHistoryLimits();
        ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.DockingEnable;
        _resetDock = true;
        Try(() =>
        {
            var layout = File.Exists(LayoutPath) ? Workspace.Read(LayoutPath) : null;
            // A layout saved before the current default resets to it once; later changes the user makes are kept.
            _resetDock = EditorDock.NeedsReset(layout, _preferences.LayoutVersion);
            if (!_resetDock) ImGui.LoadIniSettingsFromMemory(layout!);
        });
    }

    private void SaveEditorSettings()
    {
        if (_automated || _keepPreferences) return;
        _preferences.HierarchyOpen = _hierarchyOpen;
        _preferences.InspectorOpen = _inspectorOpen;
        _preferences.AssetsOpen = _assetsOpen;
        _preferences.ViewportOpen = _viewportOpen;
        _preferences.HistoryOpen = _historyOpen;
        _preferences.BakeOpen = _bakeOpen;
        _preferences.ConsoleOpen = _consoleOpen;
        _preferences.ProblemsOpen = _problemsOpen;
        _preferences.TestsOpen = _testsOpen;
        _preferences.SessionsOpen = _sessionsOpen;
        _preferences.MixerOpen = _mixerOpen;
        _preferences.StringsOpen = _stringsOpen;
        _preferences.DialogueOpen = _dialogueOpen;
        _preferences.LogicOpen = _logicOpen;
        _preferences.ProfilerOpen = _profilerOpen;
        _preferences.FrameDebuggerOpen = _frameDebuggerOpen;
        _preferences.SourceControlOpen = _sourceControlOpen;
        Try(() => _preferences.Save(PreferencesPath));
    }

    private void SaveDock()
    {
        if (_automated) return;
        Try(() => Workspace.Write(LayoutPath, ImGui.SaveIniSettingsToMemory(out _)));
        // They hold the version of the layout and the open panels, without which the layout is not used again.
        SaveEditorSettings();
    }

    private void DrawDock()
    {
        var size = ImGui.GetIO().DisplaySize;
        var available = new Vector2(size.X, MathF.Max(1, size.Y - BarHeight - StatusHeight));
        ImGui.SetNextWindowPos(new(0, BarHeight));
        ImGui.SetNextWindowSize(available);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, EditorPalette.Color(Palette.Chrome));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
        ImGui.Begin("##editorDock", Panel | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoNavFocus
            | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoScrollbar);
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();
        var id = ImGui.GetID("Workspace");
        if (_resetDock || !EditorDock.Exists(id))
        {
            EditorDock.Build(id, available, EditorDock.DefaultLayout(_sourceControlOpen, available / Scale));
            _preferences.LayoutVersion = EditorDock.LayoutVersion;
            _resetDock = false;
        }
        ImGui.PushFont(EditorFonts.Semibold);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, EditorDock.TabPadding);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new Vector2(190, 110) * Scale);
        var strip = EditorPalette.Color(Palette.TabStrip);
        ImGui.PushStyleColor(ImGuiCol.TitleBg, strip);
        ImGui.PushStyleColor(ImGuiCol.TitleBgActive, strip);
        ImGui.PushStyleColor(ImGuiCol.TitleBgCollapsed, strip);
        // ImGuiDockNodeFlags_NoCloseButton (internal): each panel closes from the X on its own tab, beside its name.
        ImGui.DockSpace(id, Vector2.Zero, (ImGuiDockNodeFlags)(1 << 15));
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(3);
        ImGui.PopFont();
        ImGui.End();

        if (ImGui.GetIO().WantSaveIniSettings)
        {
            SaveDock();
            ImGui.GetIO().WantSaveIniSettings = false;
        }
    }

    private void ResetLayout()
    {
        _hierarchyOpen = _inspectorOpen = _assetsOpen = _viewportOpen = _historyOpen = _bakeOpen = _sourceControlOpen = true;
        _profilerOpen = _frameDebuggerOpen = _consoleOpen = _problemsOpen = _testsOpen = _sessionsOpen = _mixerOpen = _stringsOpen = _dialogueOpen = _logicOpen = false;
        _guiLayoutOpen = _tilePaletteOpen = _placementOpen = _faceOpen = _animatorOpen = _slicerOpen = _rigOpen = false;
        _shaderPanelOpen = true;
        _assetTreeWidth = 220;
        _resetDock = true;
    }

    private void DrawViewMenu()
    {
        if (!EditorWidgets.BeginMenu("View")) return;
        ImGui.MenuItem(EditorDock.Viewport, "", ref _viewportOpen);
        ImGui.MenuItem(EditorDock.Hierarchy, "", ref _hierarchyOpen);
        ImGui.MenuItem(EditorDock.Inspector, ShortcutLabel(EditorCommand.ShowInspector), ref _inspectorOpen);
        ImGui.MenuItem(EditorDock.Assets, "", ref _assetsOpen);
        ImGui.MenuItem(EditorDock.History, "", ref _historyOpen);
        ImGui.MenuItem(EditorDock.Bake, "", ref _bakeOpen);
        ImGui.MenuItem("Console", ShortcutLabel(EditorCommand.ShowConsole), ref _consoleOpen);
        ImGui.MenuItem(ProblemsWindow, "", ref _problemsOpen);
        ImGui.MenuItem(TestsWindow, "", ref _testsOpen);
        ImGui.MenuItem(SessionsWindow, "", ref _sessionsOpen);
        ImGui.MenuItem(MixerWindow, "", ref _mixerOpen);
        ImGui.MenuItem(StringsWindow, "", ref _stringsOpen);
        ImGui.MenuItem(DialogueWindow, "", ref _dialogueOpen);
        ImGui.MenuItem(LogicWindow, "", ref _logicOpen);
        ImGui.MenuItem(EditorDock.SourceControl, "", ref _sourceControlOpen);
        ImGui.MenuItem("Profiler", "", ref _profilerOpen);
        ImGui.MenuItem(FrameDebuggerWindow, "", ref _frameDebuggerOpen);
        ImGui.MenuItem("GUI layout", "", ref _guiLayoutOpen, Editing);
        ImGui.MenuItem("Tile palette", "", ref _tilePaletteOpen, Editing);
        if (_play is not null) ImGui.MenuItem("Custom shaders", "", ref _shaderPanelOpen);
        ImGui.Separator();
        ImGui.MenuItem("Preferences", ShortcutLabel(EditorCommand.Preferences), ref _preferencesOpen);
        if (ImGui.MenuItem("Reset layout")) ResetLayout();
        ImGui.EndMenu();
    }

    private bool ShortcutPressed(EditorCommand command) => ShortcutAvailable(command) && _preferences.Shortcut(command).IsPressed();

    /// <summary>Whether a held command, such as vertex snap, is down. Text fields keep their keys.</summary>
    private bool ShortcutHeld(EditorCommand command) =>
        _captureShortcut is null && !ImGui.GetIO().WantTextInput && InScope(command) && _preferences.Shortcut(command).IsHeld();

    private bool ShortcutAvailable(EditorCommand command)
    {
        var io = ImGui.GetIO();
        return _captureShortcut is null && !io.WantTextInput && !ImGui.IsAnyItemActive()
            && !ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel) && InScope(command);
    }

    /// <summary>Scene keys reach the Scene View and the hierarchy when one of them has focus, and never a game that has the keyboard.</summary>
    private bool InScope(EditorCommand command) => EditorCommands.Info(command).Scope == CommandScope.Global
        || (_sceneViewFocused || _hierarchyFocused) && _playInput?.GameFocused != true;

    private void DrawPreferences()
    {
        if (!_preferencesOpen)
        {
            _captureShortcut = null;
            return;
        }
        ImGui.SetNextWindowSize(Vector2.Min(new Vector2(446, 486) * Scale, ImGui.GetIO().DisplaySize - new Vector2(24 * Scale)),
            ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(ImGui.GetIO().DisplaySize * .5f, ImGuiCond.FirstUseEver, new(.5f, .5f));
        if (_focusPreferences)
        {
            ImGui.SetNextWindowFocus();
            _focusPreferences = false;
        }
        if (EditorWidgets.BeginPanel("Preferences", ref _preferencesOpen))
        {
            if (ImGui.BeginTabBar("##preferences"))
            {
                if (EditorWidgets.Tab("General"))
                {
                    _captureShortcut = null;
                    DrawGeneralPreferences();
                    ImGui.EndTabItem();
                }
                if (EditorWidgets.Tab("Shortcuts"))
                {
                    DrawShortcutPreferences();
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }
        }
        if (!ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)) _captureShortcut = null;
        EditorWidgets.EndPanel();
    }

    private void DrawGeneralPreferences()
    {
        EditorWidgets.Section(EditorIcon.Palette, "Workspace");
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, EditorStyle.Padding(EditorDensity.Form, ImGui.GetFontSize()));
        var theme = _preferences.Theme;
        if (EnumCombo("Theme", ref theme))
        {
            _preferences.Theme = theme;
            SaveEditorSettings();
        }
        var auto = _preferences.AutoCompile;
        if (EditorWidgets.CheckProperty("Compile C# on save", ref auto))
        {
            _preferences.AutoCompile = auto;
            SaveEditorSettings();
        }
        if (EditorWidgets.Toolbar(EditorIcon.RotateCw, "Reset layout")) ResetLayout();
        EditorWidgets.Section(EditorIcon.Clock, "History");
        EditorWidgets.InputInt("Step limit", ref _historyStepLimit);
        EditorWidgets.InputInt("Memory per scene (MiB)", ref _historyMemoryMiB);
        var valid = _historyStepLimit > 0 && _historyMemoryMiB > 0;
        if (!valid) EditorWidgets.ErrorText("Both limits must be at least 1.");
        var changed = _historyStepLimit != _preferences.HistoryStepLimit || _historyMemoryMiB != _preferences.HistoryMemoryMiB;
        if (EditorWidgets.Toolbar(EditorIcon.Check, "Apply history limits", enabled: Editing && valid && changed))
        {
            _preferences.HistoryStepLimit = _historyStepLimit;
            _preferences.HistoryMemoryMiB = _historyMemoryMiB;
            ApplyHistoryLimits();
            SaveEditorSettings();
        }
        DrawAutosavePreferences();
        DrawCodeEditorPreferences();
        ImGui.PopStyleVar();
    }

    private void DrawShortcutPreferences()
    {
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            _captureShortcut = null;
            _shortcutConflict = null;
        }
        EditorWidgets.Search("##shortcuts", "Search commands or keys", ref _shortcutQuery, 128);
        if (_shortcutConflict is not null) EditorWidgets.ErrorText(_shortcutConflict);
        else EditorWidgets.EmptyState(_captureShortcut is null ? "Choose a shortcut to change it." : "Press the new shortcut. Esc cancels.");

        var remaining = ImGui.GetContentRegionAvail().Y - EditorWidgets.RowHeight * Scale - ImGui.GetStyle().ItemSpacing.Y;
        if (ImGui.BeginChild("##bindings", new Vector2(0, MathF.Max(70 * Scale, remaining))))
        {
            var any = false;
            foreach (var (command, label, _, scope) in EditorCommands.All)
            {
                var shortcut = ShortcutLabel(command);
                if (!TextFilter.Matches(shortcut, _shortcutQuery) && !TextFilter.Matches(label, _shortcutQuery)) continue;
                any = true;
                ImGui.PushID((int)command);
                var capturing = _captureShortcut == command;
                if (EditorWidgets.CommandRow(label, capturing ? "Press a key…" : shortcut, capturing)) _captureShortcut = command;
                if (scope == CommandScope.Scene && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort))
                    EditorWidgets.SetTooltip("Works while the Scene View or the hierarchy has focus.");
                ImGui.PopID();
            }
            if (!any) EditorWidgets.EmptyState("No shortcuts match this search.");
        }
        ImGui.EndChild();
        if (EditorWidgets.Toolbar(EditorIcon.RotateCcw, "Restore default shortcuts", enabled: _preferences.Shortcuts.Count > 0))
        {
            _captureShortcut = null;
            _preferences.Shortcuts.Clear();
            SaveEditorSettings();
        }
        if (_captureShortcut is not { } target || !ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows)) return;
        var io = ImGui.GetIO();
        for (var key = ImGuiKey.Tab; key <= ImGuiKey.Backslash; key++)
        {
            if (!EditorShortcut.IsSupported(key) || !ImGui.IsKeyPressed(key, repeat: false)) continue;
            var binding = new EditorShortcut(key, io.KeyCtrl, io.KeyShift, io.KeyAlt, io.KeySuper);
            if (_preferences.Bind(target, binding)) SaveEditorSettings();
            else
            {
                var owner = EditorCommands.All.First(item => _preferences.Shortcut(item.Command) == binding);
                _shortcutConflict = $"{binding} already runs {owner.Label}.";
            }
            _captureShortcut = null;
            break;
        }
    }

    private EditHistory CreateHistory(Scene scene) =>
        new(scene, _preferences.HistoryStepLimit, _preferences.HistoryMemoryMiB * 1024L * 1024);

    private void ApplyHistoryLimits()
    {
        var budget = _preferences.HistoryMemoryMiB * 1024L * 1024;
        _history.SetLimits(_preferences.HistoryStepLimit, budget);
        foreach (var document in _openScenes.Values)
            document.History.SetLimits(_preferences.HistoryStepLimit, budget);
    }

    private void DrawProfiler()
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        _managedBytesPerFrame = allocated - _lastManagedBytes;
        _lastManagedBytes = allocated;
        if (!_profilerOpen)
        {
            _gpuDebugger.Dispose();
            return;
        }

        if (_inspectorDockId != 0) ImGui.SetNextWindowDockID(_inspectorDockId, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new(420 * Scale, 400 * Scale), ImGuiCond.FirstUseEver);
        if (EditorWidgets.BeginPanel("Profiler", ref _profilerOpen))
        {
            var stats = Renderer.Stats;
            var allocator = Device.Allocator;
            var wall = Renderer.Timings.All.FirstOrDefault(series => series.Name == "Frame (wall)")?.Recent;
            var gpu = Renderer.Timings.All.FirstOrDefault(series => series.Group == "GPU" && series.Name == "Frame")?.Recent;
            if (wall is > 0) ImGui.TextUnformatted(FormattableString.Invariant($"{1000 / wall:F1} FPS   {wall:F2} ms/frame"));
            if (gpu is > 0) ImGui.TextUnformatted(FormattableString.Invariant($"GPU frame: {gpu:F2} ms"));
            ImGui.TextUnformatted($"Objects: {stats.Drawn} / {stats.Submitted}   Draw calls: {stats.DrawCalls}");
            ImGui.TextUnformatted($"Particles: {stats.LiveParticles}   Shadow casters: {stats.ShadowCasters}");
            ImGui.TextUnformatted(FormattableString.Invariant($"Managed: {_managedBytesPerFrame / 1024d:N1} KiB/frame (editor thread)"));
            ImGui.TextUnformatted(FormattableString.Invariant($"Managed heap: {GC.GetTotalMemory(false) / (1024d * 1024):N1} MiB"));
            ImGui.TextUnformatted(FormattableString.Invariant($"GPU allocations: {allocator.LiveAllocations:N0} live / {allocator.AllocationCount:N0} total"));
            ImGui.TextUnformatted(FormattableString.Invariant($"GPU memory blocks: {allocator.BlockCount:N0} live"));
            foreach (var line in Device.Streaming.Describe()) ImGui.TextUnformatted(line);
            EditorWidgets.Section(EditorIcon.Clock, "Timings (ms)");
            if (ImGui.BeginTabBar("Profiler timings"))
            {
                DrawTimingTab("CPU");
                DrawTimingTab("GPU");
                if (EditorWidgets.Tab("GPU history"))
                {
                    _gpuDebugger.Draw(Renderer.Timings);
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }
        }
        EditorWidgets.EndPanel();
    }

    private void DrawTimingTab(string group)
    {
        if (!EditorWidgets.Tab(group)) return;
        if (ImGui.BeginTable("series", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable))
        {
            ImGui.TableSetupColumn("Phase");
            ImGui.TableSetupColumn("ms", ImGuiTableColumnFlags.WidthFixed, 64 * Scale);
            ImGui.TableSetupColumn("History");
            ImGui.TableHeadersRow();
            foreach (var series in Renderer.Timings.All)
            {
                if (series.Group != group) continue;
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.TextUnformatted(series.Name);
                ImGui.TableSetColumnIndex(1);
                ImGui.TextUnformatted(FormattableString.Invariant($"{series.Recent:F3}"));
                ImGui.TableSetColumnIndex(2);
                var count = series.CopyRecent(_timingHistory);
                if (count > 0)
                    ImGui.PlotLines("##" + series.Name, ref _timingHistory[0], count, 0, "", 0, float.MaxValue, new(-1, ImGui.GetTextLineHeight()));
            }
            ImGui.EndTable();
        }
        ImGui.EndTabItem();
    }
}
