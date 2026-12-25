using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private static Vector4 Warning => EditorPalette.Warning;

    private readonly EditorConsole _console;
    private ConsoleFilter _consoleFilter = new();
    private ConsoleFilter? _consoleViewFilter;
    private ConsoleRow[] _consoleRows = [];
    private long _consoleViewVersion = -1;
    private long? _consoleExpanded;
    private bool _consoleOpen;
    private bool _focusConsole;
    private bool _consoleVisible;
    private uint _assetsDockId;
    private bool _consoleAutoScroll = true;
    /// <summary>The message right-clicked in this frame.</summary>
    private string? _consoleMenu;
    private string _consoleMenuMessage = "";

    private void ShowConsole(LogLevel? level = null)
    {
        _consoleOpen = _focusConsole = true;
        if (level is not null)
            _consoleFilter = new(Info: false, Warnings: level == LogLevel.Warning, Errors: level == LogLevel.Error,
                Collapse: _consoleFilter.Collapse);
    }

    /// <summary>Where a window of the lower area opens the first time: a tab beside Assets, or the same place while Assets is closed.</summary>
    private void PlaceWithAssets()
    {
        if (_assetsDockId != 0)
        {
            ImGui.SetNextWindowDockID(_assetsDockId, ImGuiCond.FirstUseEver);
            return;
        }
        var size = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new(size.X * .2f, size.Y * .62f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new(size.X * .60f, size.Y * .29f), ImGuiCond.FirstUseEver);
    }

    /// <summary>Where a window that works with the scene view opens the first time: over its left side, below the tools.</summary>
    private void PlaceOverSceneView(Vector2 size)
    {
        var margin = new Vector2(12, 54) * Scale;
        ImGui.SetNextWindowPos(_sceneViewMin + margin, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(Vector2.Max(new Vector2(240, 200) * Scale, Vector2.Min(size * Scale, _sceneViewSize - margin - new Vector2(12 * Scale))), ImGuiCond.FirstUseEver);
    }

    private void DrawConsole()
    {
        _consoleVisible = false;
        if (!_consoleOpen) return;
        PlaceWithAssets();
        if (_focusConsole)
        {
            ImGui.SetNextWindowFocus();
            _focusConsole = false;
        }
        _consoleVisible = EditorWidgets.BeginPanel("Console", ref _consoleOpen);
        if (!_consoleVisible)
        {
            EditorWidgets.EndPanel();
            return;
        }
        DrawConsoleToolbar();
        ImGui.Separator();

        var version = _console.Version;
        if (version != _consoleViewVersion || _consoleFilter != _consoleViewFilter)
        {
            _consoleRows = _console.View(_consoleFilter);
            _consoleViewVersion = version;
            _consoleViewFilter = _consoleFilter;
        }
        ImGui.BeginChild("##consoleLines");
        if (_consoleRows.Length == 0)
        {
            if (_console.Counts == default) EditorWidgets.EmptyState("No messages yet.");
            else
            {
                EditorWidgets.EmptyState("No messages match these filters.");
                if (EditorWidgets.Action("Show all messages")) _consoleFilter = new(Collapse: _consoleFilter.Collapse);
            }
        }
        else
        {
            ImGui.PushFont(EditorFonts.Mono);
            var expanded = Array.FindIndex(_consoleRows, row => row.Entry.Sequence == _consoleExpanded);
            DrawVisibleRows(0, expanded < 0 ? _consoleRows.Length : expanded, index => DrawConsoleRow(_consoleRows[index]));
            if (expanded >= 0)
            {
                // It is taller than the others.
                DrawConsoleRow(_consoleRows[expanded]);
                DrawVisibleRows(expanded + 1, _consoleRows.Length, index => DrawConsoleRow(_consoleRows[index]));
            }
            ImGui.PopFont();
            if (_consoleAutoScroll && ImGui.GetScrollY() >= ImGui.GetScrollMaxY()) ImGui.SetScrollHereY(1);
        }
        DrawConsoleMenu();
        ImGui.EndChild();
        EditorWidgets.EndPanel();
    }

    private void DrawConsoleToolbar()
    {
        var counts = _console.Counts;
        var filter = _consoleFilter;
        bool info = filter.Info, warnings = filter.Warnings, errors = filter.Errors, collapse = filter.Collapse;
        var search = filter.Search;
        var width = ImGui.GetContentRegionAvail().X;
        var inline = width >= 340 * Scale;
        var wide = width >= 790 * Scale;
        EditorWidgets.Toggle($"Info {counts.Info}###consoleInfo", ref info);
        if (inline) ImGui.SameLine();
        EditorWidgets.Toggle($"Warnings {counts.Warnings}###consoleWarnings", ref warnings);
        if (inline) ImGui.SameLine();
        EditorWidgets.Toggle($"Errors {counts.Errors}###consoleErrors", ref errors);
        if (wide) ImGui.SameLine(0, 20 * Scale);
        EditorWidgets.Toggle("Collapse", ref collapse);
        if (inline) ImGui.SameLine();
        EditorWidgets.Toggle("Auto-scroll", ref _consoleAutoScroll);
        if (inline) ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Trash2, "Clear"))
        {
            _console.Clear();
            _consoleExpanded = null;
        }
        if (wide) ImGui.SameLine(0, 20 * Scale);
        EditorWidgets.Search("##consoleSearch", "Search messages", ref search, 256);
        _consoleFilter = new(info, warnings, errors, search, collapse);
    }

    private void DrawConsoleRow(ConsoleRow row)
    {
        var entry = row.Entry;
        var color = entry.Level switch { >= LogLevel.Error => Error, LogLevel.Warning => Warning, _ => Muted };
        var firstLine = DisplayName(entry.Message.Split('\n')[0].TrimEnd('\r'));
        var label = $"{entry.Time:HH:mm:ss}  {firstLine}{(row.Count > 1 ? $"  ({row.Count})" : "")}##{entry.Sequence}";
        var expanded = _consoleExpanded == entry.Sequence;
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        if (EditorWidgets.SelectionRow(label, expanded)) _consoleExpanded = expanded ? null : entry.Sequence;
        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Right)) _consoleMenu = entry.Message;
        if (!expanded) return;
        ImGui.Indent();
        ImGui.PushTextWrapPos(0);
        // A line that names a place in a file, such as a stack frame, opens it.
        foreach (var line in entry.Message.Split('\n'))
        {
            var link = SourceLink.Find(line);
            if (link is not null) ImGui.PushStyleColor(ImGuiCol.Text, Accent);
            ImGui.TextUnformatted(line.TrimEnd('\r'));
            if (link is not { } place) continue;
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                EditorWidgets.SetTooltip("Open in the code editor");
            }
            if (ImGui.IsItemClicked()) OpenConsoleLink(place);
        }
        ImGui.PopTextWrapPos();
        ImGui.Unindent();
    }

    /// <summary>The menu of the row clicked last. It stays open when new messages push that row out of view.</summary>
    private void DrawConsoleMenu()
    {
        if (_consoleMenu is { } clicked)
        {
            (_consoleMenuMessage, _consoleMenu) = (clicked, null);
            ImGui.OpenPopup("Message menu");
        }
        if (!EditorWidgets.BeginPopup("Message menu")) return;
        var link = SourceLink.Find(_consoleMenuMessage);
        if (ImGui.MenuItem("Open in code editor", "", false, link is not null)) OpenConsoleLink(link!.Value);
        if (ImGui.MenuItem("Copy message")) ImGui.SetClipboardText(_consoleMenuMessage);
        ImGui.EndPopup();
    }

    private void OpenConsoleLink(SourceLink link) => Try(() => OpenSource(link.File, link.Line, link.Column));

    /// <summary>Draws the rows of <paramref name="first"/> to <paramref name="end"/> that the window shows. All have the same height.</summary>
    internal static unsafe void DrawVisibleRows(int first, int end, Action<int> draw)
    {
        var clipper = new ImGuiListClipperPtr(ImGuiNative.ImGuiListClipper_ImGuiListClipper());
        clipper.Begin(end - first);
        while (clipper.Step())
            for (var index = clipper.DisplayStart; index < clipper.DisplayEnd; index++) draw(first + index);
        clipper.Destroy();
    }
}
