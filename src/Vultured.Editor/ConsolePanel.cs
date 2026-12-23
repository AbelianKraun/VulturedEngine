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

    private void ShowConsole(LogLevel? level = null)
    {
        _consoleOpen = _focusConsole = true;
        if (level is not null)
            _consoleFilter = new(Info: false, Warnings: level == LogLevel.Warning, Errors: level == LogLevel.Error,
                Collapse: _consoleFilter.Collapse);
    }

    private void DrawConsole()
    {
        _consoleVisible = false;
        if (!_consoleOpen) return;
        if (_assetsDockId != 0) ImGui.SetNextWindowDockID(_assetsDockId, ImGuiCond.FirstUseEver);
        else
        {
            var size = ImGui.GetIO().DisplaySize;
            ImGui.SetNextWindowPos(new(size.X * .2f, size.Y * .62f), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSize(new(size.X * .60f, size.Y * .29f), ImGuiCond.FirstUseEver);
        }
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
            foreach (var row in _consoleRows) DrawConsoleRow(row);
            ImGui.PopFont();
            if (_consoleAutoScroll && ImGui.GetScrollY() >= ImGui.GetScrollMaxY()) ImGui.SetScrollHereY(1);
        }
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
        if (EditorWidgets.BeginPopupContextItem())
        {
            if (ImGui.MenuItem("Open in code editor", "", false, SourceLink.Find(entry.Message) is not null))
                OpenLink(SourceLink.Find(entry.Message)!.Value);
            if (ImGui.MenuItem("Copy message")) ImGui.SetClipboardText(entry.Message);
            ImGui.EndPopup();
        }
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
            if (ImGui.IsItemClicked()) OpenLink(place);
        }
        ImGui.PopTextWrapPos();
        ImGui.Unindent();

        void OpenLink(SourceLink link) => Try(() => OpenSource(link.File, link.Line, link.Column));
    }
}
