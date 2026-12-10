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
    private bool _historyOpen = true;
    private bool _bakeOpen = true;
    private bool _profilerOpen;
    private readonly FrameDebugger _gpuDebugger = new();
    private readonly float[] _timingHistory = new float[180];
    private uint _inspectorDockId;
    private bool _preferencesOpen;
    private bool _resetDock;
    private int _historyStepLimit;
    private int _historyMemoryMiB;
    private EditorCommand? _captureShortcut;
    private long _lastManagedBytes = GC.GetAllocatedBytesForCurrentThread();
    private long _managedBytesPerFrame;

    private string PreferencesPath => Path.Combine(_project.PathOnDisk, EditorPreferences.FileName);
    private string LayoutPath => Path.Combine(_project.PathOnDisk, EditorDock.LayoutFile);

    private void LoadEditorSettings()
    {
        Try(() => _preferences = EditorPreferences.Read(PreferencesPath));
        _hierarchyOpen = _preferences.HierarchyOpen;
        _inspectorOpen = _preferences.InspectorOpen;
        _assetsOpen = _preferences.AssetsOpen;
        _viewportOpen = _preferences.ViewportOpen;
        _historyOpen = _preferences.HistoryOpen;
        _bakeOpen = _preferences.BakeOpen;
        _consoleOpen = _preferences.ConsoleOpen;
        _profilerOpen = _preferences.ProfilerOpen;
        _sourceControlOpen = _preferences.SourceControlOpen;
        _historyStepLimit = _preferences.HistoryStepLimit;
        _historyMemoryMiB = _preferences.HistoryMemoryMiB;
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
        if (_automated) return;
        _preferences.HierarchyOpen = _hierarchyOpen;
        _preferences.InspectorOpen = _inspectorOpen;
        _preferences.AssetsOpen = _assetsOpen;
        _preferences.ViewportOpen = _viewportOpen;
        _preferences.HistoryOpen = _historyOpen;
        _preferences.BakeOpen = _bakeOpen;
        _preferences.ConsoleOpen = _consoleOpen;
        _preferences.ProfilerOpen = _profilerOpen;
        _preferences.SourceControlOpen = _sourceControlOpen;
        Try(() => _preferences.Save(PreferencesPath));
    }

    private void SaveDock()
    {
        if (!_automated) Try(() => Workspace.Write(LayoutPath, ImGui.SaveIniSettingsToMemory(out _)));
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
            EditorDock.Build(id, available, EditorDock.DefaultLayout(_sourceControlOpen));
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
        _resetDock = true;
    }

    private void DrawViewMenu()
    {
        if (!EditorWidgets.BeginMenu("View")) return;
        ImGui.MenuItem(EditorDock.Viewport, "", ref _viewportOpen);
        ImGui.MenuItem(EditorDock.Hierarchy, "", ref _hierarchyOpen);
        ImGui.MenuItem(EditorDock.Inspector, "", ref _inspectorOpen);
        ImGui.MenuItem(EditorDock.Assets, "", ref _assetsOpen);
        ImGui.MenuItem(EditorDock.History, "", ref _historyOpen);
        ImGui.MenuItem(EditorDock.Bake, "", ref _bakeOpen);
        ImGui.MenuItem("Console", "", ref _consoleOpen);
        ImGui.MenuItem(EditorDock.SourceControl, "", ref _sourceControlOpen);
        ImGui.MenuItem("Profiler", "", ref _profilerOpen);
        ImGui.MenuItem("GUI layout", "", ref _guiLayoutOpen, Editing);
        if (_play is not null) ImGui.MenuItem("Custom shaders", "", ref _shaderPanelOpen);
        ImGui.Separator();
        ImGui.MenuItem("Preferences", "", ref _preferencesOpen);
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
        ImGui.SetNextWindowSize(new(430 * Scale, 550 * Scale), ImGuiCond.FirstUseEver);
        if (EditorWidgets.BeginPanel("Preferences", ref _preferencesOpen))
        {
            EditorWidgets.Section(EditorIcon.Settings, "Appearance");
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, EditorStyle.Padding(EditorDensity.Form, ImGui.GetFontSize()));
            var theme = _preferences.Theme;
            EditorWidgets.PropertyValue("Theme", 150);
            if (EnumCombo("##Theme", ref theme))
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
            EditorWidgets.PropertyValue("Step limit", 150);
            EditorWidgets.InputInt("##stepLimit", ref _historyStepLimit);
            EditorWidgets.PropertyValue("Memory per scene (MiB)", 150);
            EditorWidgets.InputInt("##memoryLimit", ref _historyMemoryMiB);
            ImGui.BeginDisabled(!Editing || _historyStepLimit < 1 || _historyMemoryMiB < 1
                || (_historyStepLimit == _preferences.HistoryStepLimit && _historyMemoryMiB == _preferences.HistoryMemoryMiB));
            if (EditorWidgets.Action("Apply history limits"))
            {
                _preferences.HistoryStepLimit = _historyStepLimit;
                _preferences.HistoryMemoryMiB = _historyMemoryMiB;
                ApplyHistoryLimits();
                SaveEditorSettings();
            }
            ImGui.EndDisabled();
            EditorWidgets.Section(EditorIcon.Settings, "Shortcuts");
            foreach (var (command, label, _, scope) in EditorCommands.All)
            {
                ImGui.PushID((int)command);
                var binding = _captureShortcut == command ? "Press a key…" : _preferences.Shortcut(command).ToString();
                if (EditorWidgets.Action($"{binding}###binding", minimumWidth: 125)) _captureShortcut = command;
                ImGui.SameLine();
                ImGui.TextUnformatted(label);
                if (scope == CommandScope.Scene && ImGui.IsItemHovered())
                    EditorWidgets.SetTooltip("Works while the Scene View or the hierarchy has focus.");
                ImGui.PopID();
            }
            if (EditorWidgets.Action("Restore default shortcuts"))
            {
                _captureShortcut = null;
                _preferences.Shortcuts.Clear();
                SaveEditorSettings();
            }
            if (_captureShortcut is { } capturing && ImGui.IsWindowFocused())
            {
                var io = ImGui.GetIO();
                if (ImGui.IsKeyPressed(ImGuiKey.Escape, repeat: false)) _captureShortcut = null;
                else
                {
                    for (var key = ImGuiKey.Tab; key <= ImGuiKey.Backslash; key++)
                    {
                        if (!EditorShortcut.IsSupported(key) || !ImGui.IsKeyPressed(key, repeat: false)) continue;
                        if (_preferences.Bind(capturing, new(key, io.KeyCtrl, io.KeyShift, io.KeyAlt, io.KeySuper)))
                            SaveEditorSettings();
                        else Report("That shortcut is already assigned.", error: true);
                        _captureShortcut = null;
                        break;
                    }
                }
            }
            ImGui.PopStyleVar();
        }
        EditorWidgets.EndPanel();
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
            ImGui.TextUnformatted($"Managed: {_managedBytesPerFrame / 1024d:N1} KiB/frame (editor thread)");
            ImGui.TextUnformatted($"Managed heap: {GC.GetTotalMemory(false) / (1024d * 1024):N1} MiB");
            ImGui.TextUnformatted($"GPU allocations: {allocator.LiveAllocations:N0} live / {allocator.AllocationCount:N0} total");
            ImGui.TextUnformatted($"GPU memory blocks: {allocator.BlockCount:N0} live");
            EditorWidgets.Section(EditorIcon.Clock, "Timings (ms)");
            if (ImGui.BeginTabBar("Profiler timings"))
            {
                DrawTimingTab("CPU");
                DrawTimingTab("GPU");
                if (EditorWidgets.Tab("Frame debugger"))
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
