using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private (EditHistory History, int Position)? _shownHistory;

    private void DrawHistory()
    {
        if (!_historyOpen) return;
        ImGui.SetNextWindowSize(new Vector2(280, 220) * Scale, ImGuiCond.FirstUseEver);
        if (EditorWidgets.BeginPanel(EditorDock.History, ref _historyOpen))
        {
            EditorWidgets.ColoredText(Muted, FormattableString.Invariant($"{_history.Steps.Count}/{_history.StepLimit} steps   {_history.Bytes / 1024d:0.0} KiB"));
            ImGui.Separator();
            var position = _history.Position;
            var target = position;
            var reveal = _shownHistory != (_history, position);
            _shownHistory = (_history, position);
            ImGui.BeginDisabled(!Editing || _transformDrag is not null || _colliderEdit is not null || _collider2DEdit is not null || _outlineDrag is not null);
            if (EditorWidgets.SelectionRow(_history.Trimmed ? "Oldest retained state" : "Opened scene", position == 0)) target = 0;
            if (reveal && position == 0) ImGui.SetScrollHereY(0.5f);
            for (var index = 0; index < _history.Steps.Count; index++)
            {
                var name = _history.Steps[index].Name.Replace("##", "# #", StringComparison.Ordinal);
                if (EditorWidgets.SelectionRow($"{name}##history{index}", position == index + 1)) target = index + 1;
                if (reveal && position == index + 1) ImGui.SetScrollHereY(0.5f);
            }
            ImGui.EndDisabled();
            if (target != position) Try(() => JumpHistory(target));
        }
        EditorWidgets.EndPanel();
    }
}
