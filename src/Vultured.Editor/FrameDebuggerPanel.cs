using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private const string FrameDebuggerWindow = "Frame Debugger";

    private bool _frameDebuggerOpen;
    private FrameReport? _frame;
    private bool _capturing;
    private int _frameDraw = -1;
    /// <summary>Scrolls the list to the chosen draw and opens the passes around it, after a step.</summary>
    private bool _showFrameDraw;
    private (bool Texture, int Image) _frameImage;
    private int _frameSlice;
    private FramePicture? _framePicture;
    private PictureView _frameView = new();
    private bool _frameViewSet;
    private string? _framePictureError;
    private FrameImage? _frameImageOnScreen;

    private void DrawFrameDebugger()
    {
        if (!_frameDebuggerOpen)
        {
            // A capture holds the nodes it names and a picture as large as the window.
            (_frame, _framePicture, _frameDraw) = (null, null, -1);
            return;
        }
        if (_assetsDockId != 0) ImGui.SetNextWindowDockID(_assetsDockId, ImGuiCond.FirstUseEver);
        else ImGui.SetNextWindowSize(new Vector2(960, 520) * Scale, ImGuiCond.FirstUseEver);
        if (EditorWidgets.BeginPanel(FrameDebuggerWindow, ref _frameDebuggerOpen))
        {
            DrawFrameToolbar();
            if (_frame is not { } frame)
                EditorWidgets.EmptyState("Capture a frame to see its passes and draw calls, and what each of them left in its targets.");
            else
            {
                var size = ImGui.GetContentRegionAvail();
                var wide = size.X > 640 * Scale;
                ImGui.BeginChild("##framePasses", wide ? new Vector2(size.X * 0.36f, 0) : new Vector2(0, size.Y * 0.4f));
                for (var index = 0; index < frame.Passes.Count; index++) DrawFramePass(frame.Passes[index], index);
                _showFrameDraw = false;
                ImGui.EndChild();
                if (wide) ImGui.SameLine();
                ImGui.BeginChild("##frameDraw");
                if (_frameDraw >= 0) DrawFrameDraw(frame, frame.Draws[_frameDraw]);
                else EditorWidgets.EmptyState("Choose a draw.");
                ImGui.EndChild();
            }
        }
        EditorWidgets.EndPanel();
    }

    private void DrawFrameToolbar()
    {
        if (EditorWidgets.Toolbar(EditorIcon.Camera, "Capture", EditorTone.Primary, !_capturing)) CaptureFrame();
        if (_frame is not { } frame) return;
        ImGui.SameLine();
        ImGui.BeginDisabled(_frameDraw <= 0);
        if (EditorWidgets.Action("Previous")) ChooseFrameDraw(_frameDraw - 1);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(_frameDraw >= frame.Draws.Count - 1);
        if (EditorWidgets.Action("Next")) ChooseFrameDraw(_frameDraw + 1);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.SetNextItemWidth(220 * Scale);
        var target = _frameDraw >= 0 ? frame.Draws[_frameDraw].Target : "";
        if (EditorWidgets.BeginCombo("##frameTarget", "Go to target"))
        {
            // Each image after the last draw that wrote it, which is how the frame goes on to use it.
            foreach (var name in frame.Draws.SelectMany(draw => draw.Targets).Select(image => image.Name).Distinct())
                if (EditorWidgets.SelectionRow(name, name == target))
                {
                    var choice = FrameChoice.Find(frame, null, null, name, null);
                    ChooseFrameDraw(choice.Draw.Index, choice.Image);
                }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(FormattableString.Invariant($"{frame.DrawCalls} draw calls   {frame.Triangles:N0} triangles   GPU {frame.GpuMs ?? 0:F2} ms"));
        ImGui.Separator();
    }

    private void CaptureFrame()
    {
        _capturing = true;
        Renderer.CaptureFrame(frame =>
        {
            _capturing = false;
            if (!_frameDebuggerOpen) return;
            // The same draw again, or the first one of the scene.
            var before = _frame is { } last && _frameDraw >= 0 ? FrameReportBuilder.KeyOf(last, _frameDraw) : null;
            _frame = frame;
            var same = frame.Draws.FirstOrDefault(draw => before is not null && FrameReportBuilder.KeyOf(frame, draw.Index) == before)
                ?? frame.Draws.FirstOrDefault(draw => draw is { Node: not null, Targets: [{ IsDepth: false }, ..] }) ?? frame.Draws.FirstOrDefault();
            if (same is null) _frameDraw = -1;
            else ChooseFrameDraw(same.Index, same.Index == _frameDraw ? _frameImage.Image : 0);
        });
    }

    private void ChooseFrameDraw(int draw, int image = 0)
    {
        _frameDraw = draw;
        _showFrameDraw = true;
        ChooseFrameImage(texture: false, image);
    }

    private void ChooseFrameImage(bool texture, int image, int slice = 0)
    {
        (_frameImage, _frameSlice) = ((texture, image), slice);
        _framePictureError = null;
        var draw = _frame!.Draws[_frameDraw];
        if (image >= (texture ? draw.Textures.Count : draw.Targets.Count))
        {
            _framePicture = null;
            return;
        }
        var asked = (_frame, draw, _frameImage, slice);
        Renderer.InspectFrame(new FrameChoice(draw, texture, image).Inspection(_frame, slice, picture =>
        {
            if (!Current()) return;
            // A range that someone set stays while they step through the draws of a target.
            if (!_frameViewSet || _framePicture?.Name != picture.Name) (_frameView, _frameViewSet) = (picture.View(_frameView.Channel), false);
            _framePicture = picture;
            ShowFramePicture();
        }, problem =>
        {
            if (Current()) (_framePicture, _framePictureError) = (null, problem);
        }));

        bool Current() => _frame is { } frame && _frameDraw >= 0 && _frameDraw < frame.Draws.Count && (frame, frame.Draws[_frameDraw], _frameImage, _frameSlice) == asked;
    }

    private void ShowFramePicture()
    {
        if (_framePicture is { } picture) (_frameImageOnScreen ??= Own(new FrameImage(Device, Ui))).Show(picture, _frameView);
    }

    /// <summary>The picture of the panel as ImGui draws it.</summary>
    private sealed class FrameImage(GraphicsDevice device, DebugUi ui) : IDisposable
    {
        private Texture? _texture;
        public nint Id { get; private set; }

        public void Show(FramePicture picture, PictureView view)
        {
            var previous = _texture;
            _texture = new Texture(device, picture.Width, picture.Height, picture.ToRgba(view), name: "Frame debugger picture");
            if (previous is null) Id = ui.RegisterTexture(_texture);
            else
            {
                device.WaitIdle();
                ui.ReplaceTexture(Id, _texture);
                previous.Dispose();
            }
        }

        public void Dispose() => _texture?.Dispose();
    }

    /// <param name="place">Its place beside other passes, so that it stays open in the next capture.</param>
    private void DrawFramePass(FramePass pass, int place)
    {
        if (_showFrameDraw && pass.AllDraws.Any(draw => draw.Index == _frameDraw)) ImGui.SetNextItemOpen(true);
        var count = pass.AllDraws.Count;
        ImGui.PushID(place);
        ImGui.PushID(pass.Name);
        var detail = FormattableString.Invariant($"{count}") + (pass.GpuMs is { } ms ? FormattableString.Invariant($"   {ms:F2} ms") : "");
        var width = ImGui.CalcTextSize(detail).X;
        var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - width;
        var flags = ImGuiTreeNodeFlags.SpanAvailWidth | (count == 0 && pass.Passes.Count == 0 ? ImGuiTreeNodeFlags.Leaf : ImGuiTreeNodeFlags.None);
        var open = EditorWidgets.TreeRow(EditorIcon.Layers, pass.Name, flags, width / Scale + 8);
        ImGui.SameLine(right);
        EditorWidgets.ColoredText(EditorPalette.Muted, detail);
        if (open)
        {
            // In the order of the frame: the draws of the pass itself can lie between the passes inside it.
            var inner = 0;
            foreach (var draw in pass.Draws)
            {
                while (inner < pass.Passes.Count && (pass.Passes[inner].AllDraws is not [var first, ..] || first.Index < draw.Index))
                    DrawFramePass(pass.Passes[inner], inner++);
                DrawFrameRow(draw);
            }
            while (inner < pass.Passes.Count) DrawFramePass(pass.Passes[inner], inner++);
            ImGui.TreePop();
        }
        ImGui.PopID();
        ImGui.PopID();
    }

    private void DrawFrameRow(FrameDraw draw)
    {
        var height = (float)EditorDensity.Dense * Scale;
        var at = ImGui.GetCursorScreenPos();
        // A pass can have thousands of rows. One row beside the visible ones stays, for the arrow keys.
        if (!(_showFrameDraw && draw.Index == _frameDraw) && !ImGui.IsRectVisible(at - new Vector2(0, height), at + new Vector2(1, 2 * height)))
        {
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, 0));
            ImGui.Dummy(new(0, height));
            ImGui.PopStyleVar();
            return;
        }
        var name = draw.Nodes.Count switch { 0 => draw.Pipeline, 1 => draw.Nodes[0].Name, var many => $"{draw.Nodes[0].Name} and {many - 1} more" };
        if (EditorWidgets.SelectionRow($"{draw.Index}  {DisplayName(name)}###{draw.Index}", draw.Index == _frameDraw)) ChooseFrameDraw(draw.Index);
        if (_showFrameDraw && draw.Index == _frameDraw && !ImGui.IsItemVisible()) ImGui.SetScrollHereY();
    }

    private void DrawFrameDraw(FrameReport frame, FrameDraw draw)
    {
        DrawFramePictureTools(draw);
        var area = ImGui.GetContentRegionAvail();
        var beside = area.X > 620 * Scale;
        if (beside) ImGui.BeginChild("##framePicture", new Vector2(area.X * 0.6f, 0));
        DrawFramePicture(beside);
        if (beside)
        {
            ImGui.EndChild();
            ImGui.SameLine();
            ImGui.BeginChild("##frameDetails");
        }
        DrawFrameDetails(frame, draw);
        if (beside) ImGui.EndChild();
    }

    /// <param name="fill">Whether it may use the whole height.</param>
    private void DrawFramePicture(bool fill)
    {
        if (_framePictureError is { } problem) EditorWidgets.ErrorText(problem);
        else if (_framePicture is { } picture)
        {
            var room = ImGui.GetContentRegionAvail();
            var scale = MathF.Min(room.X / picture.Width, MathF.Max(120 * Scale, fill ? room.Y : room.Y * 0.62f) / picture.Height);
            var corner = ImGui.GetCursorScreenPos();
            ImGui.Image(_frameImageOnScreen!.Id, new Vector2(picture.Width, picture.Height) * scale);
            if (ImGui.IsItemHovered())
            {
                var at = (ImGui.GetMousePos() - corner) / scale;
                var (x, y) = (Math.Clamp((int)at.X, 0, picture.Width - 1), Math.Clamp((int)at.Y, 0, picture.Height - 1));
                var value = picture[x, y];
                EditorWidgets.SetTooltip(FormattableString.Invariant($"{x}, {y}: ") + (picture.IsDepth ? FormattableString.Invariant($"{value.X:F6}")
                    : FormattableString.Invariant($"{value.X:G4}  {value.Y:G4}  {value.Z:G4}  {value.W:G4}")));
            }
        }
    }

    private void DrawFramePictureTools(FrameDraw draw)
    {
        if (draw.Targets.Count == 0 && draw.Textures.Count == 0) return;
        var (texture, image) = _frameImage;
        var shown = texture && image < draw.Textures.Count ? $"{draw.Textures[image].Slot}: {draw.Textures[image].Name}"
            : !texture && image < draw.Targets.Count ? draw.Targets[image].Name : "None";
        ImGui.SetNextItemWidth(240 * Scale);
        if (EditorWidgets.BeginCombo("##frameImage", shown))
        {
            EditorWidgets.MenuHeading("Targets");
            for (var index = 0; index < draw.Targets.Count; index++)
                if (EditorWidgets.SelectionRow($"{DisplayName(draw.Targets[index].Name)}###target{index}", !texture && index == image)) ChooseFrameImage(false, index);
            EditorWidgets.MenuHeading("Textures");
            for (var index = 0; index < draw.Textures.Count; index++)
                if (EditorWidgets.SelectionRow($"{draw.Textures[index].Slot}: {DisplayName(draw.Textures[index].Name)}###texture{index}", texture && index == image)) ChooseFrameImage(true, index);
            ImGui.EndCombo();
        }
        var view = _frameView;
        var changed = false;
        ImGui.SameLine();
        ImGui.SetNextItemWidth(70 * Scale);
        if (EditorWidgets.BeginCombo("##frameChannel", view.Channel.ToString().ToUpperInvariant()))
        {
            foreach (var channel in Enum.GetValues<PictureChannel>())
                if (EditorWidgets.SelectionRow(channel.ToString().ToUpperInvariant(), channel == view.Channel)) (view, changed) = (view with { Channel = channel }, true);
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        var (black, white) = (view.Min, view.Max);
        ImGui.SetNextItemWidth(80 * Scale);
        if (EditorWidgets.DragFloat("##frameMin", ref black, 0.005f, format: "%.4f")) (view, changed) = (view with { Min = black }, true);
        if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip("The value shown black");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(80 * Scale);
        if (EditorWidgets.DragFloat("##frameMax", ref white, 0.005f, format: "%.4f")) (view, changed) = (view with { Max = white }, true);
        if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip("The value shown white");
        ImGui.SameLine();
        ImGui.BeginDisabled(_framePicture is null);
        if (EditorWidgets.Action("Fit")) (view, changed) = (_framePicture!.Fit(view), true);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("Spread the values the image has from black to white");
        ImGui.SameLine();
        var gamma = view.Gamma;
        if (EditorWidgets.Toggle("Gamma", ref gamma)) (view, changed) = (view with { Gamma = gamma }, true);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(60 * Scale);
        var slice = _frameSlice;
        if (ImGui.InputInt("Slice", ref slice, 0) && slice >= 0) ChooseFrameImage(texture, image, slice);
        if (!changed) return;
        (_frameView, _frameViewSet) = (view, true);
        ShowFramePicture();
    }

    private void DrawFrameDetails(FrameReport frame, FrameDraw draw)
    {
        EditorWidgets.Section(EditorIcon.Box, $"{draw.Kind} {draw.Index}");
        Row("Pass", frame.PassOf(draw)?.Name ?? "");
        for (var index = 0; index < Math.Min(draw.Nodes.Count, 32); index++)
        {
            var node = draw.Nodes[index];
            ImGui.PushID(index);
            EditorWidgets.PropertyValue(index == 0 ? "Nodes" : "");
            if (EditorWidgets.SelectionRow(node.Name, _selection.Ids.Contains(node.Id)) && SceneEditing.Traverse(Scene.Root).Any(candidate => candidate.Id == node.Id))
                _selection.Replace(node.Id);
            ImGui.PopID();
        }
        Row("Pipeline", draw.Pipeline);
        if (draw.Kind == FrameDrawKind.Draw)
        {
            Row("Triangles", draw.IsIndirect ? "Decided by the graphics card" : FormattableString.Invariant($"{draw.Triangles:N0}"));
            Row("Instances", FormattableString.Invariant($"{draw.Instances}"));
        }
        if (draw.Mesh is { } mesh) Row("Mesh", mesh);
        if (draw.Material is { } material) Row("Material", material);
        if (draw.SplitReason is { } reason) Row("Not batched because of", reason);
        if (draw.State is { } state)
        {
            Row("Blending", state.Blend);
            Row("Depth", $"{state.DepthTest}, {(state.DepthWrite ? "written" : "not written")}");
            Row("Culled faces", state.Cull);
            Row("Topology", state.Wireframe ? $"{state.Topology}, wireframe" : state.Topology);
        }
        foreach (var texture in draw.Textures)
            if (texture.MissingLevels > 0) Row("Streaming", $"{texture.Slot}: {texture.Name} without its {(texture.MissingLevels == 1 ? "largest mip level" : $"{texture.MissingLevels} largest mip levels")}");
        foreach (var target in draw.Targets) Row("Target", $"{target.Name}, {target.Width}x{target.Height} {target.Format}{(target.Samples > 1 ? $", {target.Samples} samples" : "")}");

        static void Row(string label, string value)
        {
            EditorWidgets.PropertyValue(label);
            EditorWidgets.WrappedText(value);
        }
    }
}
