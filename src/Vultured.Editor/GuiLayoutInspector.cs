using System.Numerics;
using Vultured.Ui;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private bool _guiLayoutOpen;
    private Vector2 _guiPreviewSize = new(1280, 720);

    private void DrawGuiLayout()
    {
        if (!_guiLayoutOpen) return;
        ImGui.SetNextWindowSize(new Vector2(700, 500) * Scale, ImGuiCond.FirstUseEver);
        var visible = EditorWidgets.BeginPanel("GUI layout", ref _guiLayoutOpen);
        try { if (visible) DrawGuiLayoutContent(); }
        finally { ImGui.End(); }
    }

    private void DrawGuiLayoutContent()
    {
        EditorWidgets.DragFloat2("Preview size", ref _guiPreviewSize, 1, 200, 4096);
        _guiPreviewSize = Vector2.Clamp(_guiPreviewSize, new Vector2(200), new Vector2(4096));
        var preview = new Gui(Gui.Font, _editScene.LightUiTheme ? Theme.Light() : Theme.Dark());
        var widgets = new Dictionary<Node, Widget>();
        foreach (var node in SceneEditing.Traverse(_editScene.Root))
            if (node.Components?.Widget is { } settings)
            {
                var widget = SceneRuntime.CreateWidget(node, settings, key => _graphics.ResolveTexture(key));
                SceneRuntime.AttachWidget(node, widget, preview.Root, widgets);
            }
        preview.Update(new GuiInput(), _guiPreviewSize, 0);
        var available = ImGui.GetContentRegionAvail();
        var zoom = MathF.Max(0.05f, MathF.Min(available.X / _guiPreviewSize.X, MathF.Max(70, available.Y - 146 * Scale) / _guiPreviewSize.Y));
        var size = zoom * _guiPreviewSize;
        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("Screen", size);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(origin, origin + size, 0xff232323);
        draw.PushClipRect(origin, origin + size, true);
        Node? hovered = null;
        var mouse = (ImGui.GetIO().MousePos - origin) / zoom;
        foreach (var (node, widget) in widgets)
        {
            if (!widget.Visible || widget.Bounds.Width <= 0 || widget.Bounds.Height <= 0) continue;
            var bounds = widget.Bounds;
            var hit = bounds.Contains(mouse);
            for (var parent = widget.Parent; parent is not null; parent = parent.Parent)
                if (parent is ScrollView && !parent.Bounds.Contains(mouse)) hit = false;
            if (hit && ImGui.IsItemHovered()) hovered = node;
            var start = origin + zoom * bounds.Position;
            var end = start + zoom * bounds.Size;
            var selected = _selection.Ids.Contains(node.Id);
            draw.AddRectFilled(start, end, selected ? 0x80547f92 : 0x70504843);
            draw.AddRect(start, end, selected ? 0xff6ed2ff : 0xff91857d);
            draw.PushClipRect(start, end, true);
            draw.AddText(start + new Vector2(3), 0xffeeeeee, node.Components!.Widget!.Text ?? node.Name);
            draw.PopClipRect();
        }
        draw.PopClipRect();
        if (ImGui.IsItemClicked() && hovered is not null) _selection.Apply([hovered.Id], MouseSelectionMode());

        if (_selection.Ids.Count == 1 && widgets.Keys.FirstOrDefault(node => node.Id == _selection.Active) is { Components.Widget: { } value } selectedNode)
        {
            ImGui.TextUnformatted(selectedNode.Name);
            var extent = new Vector2(value.Width, value.Height);
            var margin = value.Margin;
            var horizontal = value.Horizontal;
            var vertical = value.Vertical;
            DragEdit($"GUI size {selectedNode.Id}", EditorWidgets.DragFloat2("Width / height (0 = auto)", ref extent, 1, 0, 4096),
                () => Apply(settings => settings with { Width = extent.X, Height = extent.Y }), [selectedNode], $"Resize {selectedNode.Name}");
            DragEdit($"GUI margins {selectedNode.Id}", EditorWidgets.DragFloat4("Margins", ref margin, 1, 0, 4096),
                () => Apply(settings => settings with { Margin = margin }), [selectedNode], $"Change margins of {selectedNode.Name}");
            if (EnumCombo("Horizontal anchor", ref horizontal))
                Try(() => MutateNode($"Change horizontal anchor of {selectedNode.Name}", selectedNode,
                    () => Apply(settings => settings with { Horizontal = horizontal })));
            if (EnumCombo("Vertical anchor", ref vertical))
                Try(() => MutateNode($"Change vertical anchor of {selectedNode.Name}", selectedNode,
                    () => Apply(settings => settings with { Vertical = vertical })));

            void Apply(Func<UiWidgetSettings, UiWidgetSettings> edit)
            {
                var components = selectedNode.Components!;
                var updated = edit(components.Widget!);
                selectedNode.Components = components with { Widget = updated };
                if (_componentNode == selectedNode && _componentType?.Name == "widget")
                    EditComponent(selectedNode, _componentType, updated);
            }
        }
    }
}
