using System.Numerics;
using Vultured.Ui;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private bool _guiLayoutOpen;
    private Vector2 _guiPreviewSize = new(1280, 720);
    private readonly SceneNodeList _widgetNodes = new(node => node.Components?.Widget is not null);
    private (Vector2 Size, bool Light, int Texts) _guiPreviewLook;
    private (Node Node, Node? Holder, UiWidgetSettings Settings, string Name, bool Visible, Texture? Image, Texture? Skin)[] _guiPreviewParts = [];
    private Dictionary<Node, Widget> _guiPreview = [];

    private void DrawGuiLayout()
    {
        if (!_guiLayoutOpen) return;
        PlaceOverSceneView(new(700, 480));
        var visible = EditorWidgets.BeginPanel("GUI layout", ref _guiLayoutOpen);
        try { if (visible) DrawGuiLayoutContent(); }
        finally { EditorWidgets.EndPanel(); }
    }

    /// <summary>The widgets of the scene laid out at the preview size, made again when one of them, what holds it, the size, the theme or the texts change.</summary>
    private Dictionary<Node, Widget> PreviewWidgets()
    {
        var look = (_guiPreviewSize, _editScene.LightUiTheme, _previewTextsVersion);
        var parts = _widgetNodes.Of(_editScene, SceneVersion).Select(node =>
        {
            var settings = node.Components!.Widget!;
            return (node, HolderOf(node), settings, node.Name, node.VisibleInHierarchy, Resolve(settings.Image), Resolve(settings.Skin));
        }).ToArray();
        if (look == _guiPreviewLook && parts.SequenceEqual(_guiPreviewParts)) return _guiPreview;
        (_guiPreviewLook, _guiPreviewParts, _guiPreview) = (look, parts, []);
        var preview = new Gui(Gui.Font, _editScene.LightUiTheme ? Theme.Light() : Theme.Dark());
        foreach (var (node, _, settings, _, _, _, _) in parts)
            SceneWidgets.Attach(node, SceneWidgets.Create(node, settings, Resolve, texts: _previewTexts), preview.Root, _guiPreview);
        preview.Update(new GuiInput(), _guiPreviewSize, 0);
        return _guiPreview;

        Texture? Resolve(string? key) => key is null ? null : _graphics.ResolveTexture(key);

        static Node? HolderOf(Node node)
        {
            var holder = node.Parent;
            while (holder is not null && holder.Components?.Widget is null) holder = holder.Parent;
            return holder;
        }
    }

    private void DrawGuiLayoutContent()
    {
        EditorWidgets.DragFloat2("Preview size", ref _guiPreviewSize, 1, 200, 4096);
        _guiPreviewSize = Vector2.Clamp(_guiPreviewSize, new Vector2(200), new Vector2(4096));
        var widgets = PreviewWidgets();
        if (widgets.Count == 0)
        {
            EditorWidgets.EmptyState("This scene has no widgets. Add a UI widget component to an object.");
            return;
        }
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
            draw.AddText(start + new Vector2(3), 0xffeeeeee, (node.Components!.Widget!.TextKey is { } key ? _previewTexts.Text(key) : node.Components.Widget.Text) ?? node.Name);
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

            }
        }
    }
}
