using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>
/// The Rig editor: makes the bones, meshes and weights of a character out of sprites, and poses and keys its clips. It
/// saves by itself, as the Animator window does.
/// </summary>
internal sealed partial class EditorApp
{
    private const string RigWindow = "Rig editor";
    private const int RigUndoSteps = 100;

    private enum RigMode { Bones, Mesh, Weights, Animate }
    private enum RigGrab { None, Head, Tip, Body, New, Part, Vertex, Paint, Pan }

    /// <param name="From">The point of the rig the pointer took it at.</param>
    private sealed record RigDrag(RigGrab Grab, string? Bone, Vector2 From, SpriteRigAsset Before)
    {
        public bool Moved { get; set; }
        /// <summary>The loose values that the bone had before the drag. Null when the clip placed it.</summary>
        public BoneValues? Loose { get; init; }
        /// <summary>The last dab of the brush, in seconds.</summary>
        public double Dabbed { get; set; }
    }

    private bool _rigOpen, _rigFocused, _focusRig, _rigUnsaved, _rigPlaying, _rigKeep = true, _rigAdd, _rigAutoKey = true;
    private string? _rigKey, _rigBone, _rigPart, _rigSprite, _rigClip, _rigField, _rigWarned;
    private SpriteRigAsset? _rig;
    private readonly List<SpriteRigAsset> _rigUndo = [], _rigRedo = [];
    private OpenFile? _rigFile;
    private double _nextRigSave, _nextRigSync;
    private RigMode _rigMode;
    private RigDrag? _rigDrag;
    private int _rigVertex = -1;
    /// <summary>Screen pixels per world unit, 0 until the rig is first fitted into the window.</summary>
    private float _rigZoom;
    private Vector2 _rigPan;
    /// <summary>The size of the canvas the rig was fitted into, while nobody has moved the view since.</summary>
    private Vector2? _rigFitted;
    private float _rigTime;
    private readonly Dictionary<string, BoneValues> _rigMoved = [];
    private (float Spacing, int Padding, float Falloff) _rigMesh = (12, 2, 0);
    private (float Radius, float Strength, WeightBrush2D Kind) _rigBrush = (16, 0.5f, WeightBrush2D.Add);
    private readonly HashSet<string> _rigBinding = [];
    private Node? _rigNode;
    private Scene? _rigStage;

    private TilePalette RigImage => field ??= Own(new TilePalette(Device, Ui));

    /// <summary>The image of the open rig, or null while it has none: <see cref="RigImage"/> then still holds that of another.</summary>
    private TilePalette? RigPicture => _rig?.Texture is { Length: > 0 } ? RigImage : null;

    private void OpenRig(string? key)
    {
        _rigOpen = _focusRig = true;
        if (key is null || key == _rigKey) return;
        if (_rigUnsaved) SaveRig();
        var file = new OpenFile(_assets.TextureFile(key));
        var rig = _assets.ReadSpriteRig(key);
        (_rigKey, _rig, _rigUnsaved, _rigFile) = (key, rig, false, file);
        (_rigBone, _rigPart, _rigSprite, _rigClip, _rigDrag, _rigWarned) = (null, null, null, rig.Clips.FirstOrDefault()?.Name, null, null);
        (_rigVertex, _rigZoom, _rigTime, _rigPlaying) = (-1, 0, 0, false);
        _rigUndo.Clear();
        _rigRedo.Clear();
        _rigMoved.Clear();
        _rigBinding.Clear();
        _rigKeys.Clear();
    }

    private void SaveRig()
    {
        if (!_rigUnsaved || _rigKey is not { } key || _rig is not { } rig) return;
        _nextRigSave = Time.UnscaledTotal + 1;
        if (_rigFile!.Changed) throw OpenFile.Conflict(key);
        using (_project.Lock()) _assets.WriteSpriteRig(key, rig, overwrite: true);
        (_rigUnsaved, _nextRigSave) = (false, 0);
        _rigFile.Written();
        ShowSavedRig();
        _scanProject = true;
    }

    private void ShowSavedRig()
    {
        _graphics.ForgetSpriteRigs();
        if (Editing) _graphics.Bind(_editScene);
    }

    /// <summary>Takes over a rig that something else wrote, and closes one that is gone.</summary>
    private void SyncRig()
    {
        if (_rigKey is not { } key || _rigUnsaved && !_rigFile!.Changed || _rigDrag is not null || Time.UnscaledTotal < _nextRigSync) return;
        _nextRigSync = Time.UnscaledTotal + .25;
        if (!File.Exists(_assets.TextureFile(key)))
        {
            (_rigKey, _rig, _rigFile, _rigUnsaved) = (null, null, null, false);
            return;
        }
        var rig = _rigFile!.Read(_rig, () => _assets.ReadSpriteRig(key));
        if (ReferenceEquals(rig, _rig)) return;
        KeepRigUndo(_rig!);
        if (_rigUnsaved) Report(OpenFile.Overtaken(key), error: true);
        (_rig, _rigUnsaved, _rigField) = (rig, false, null);
        ForgetLooseBones();
        ShowSavedRig();
    }

    /// <summary>Drops the pose of bones that the rig no longer has.</summary>
    private void ForgetLooseBones()
    {
        foreach (var bone in _rigMoved.Keys.Where(bone => _rig!.FindBone(bone) is null).ToArray()) _rigMoved.Remove(bone);
    }

    private void KeepRigUndo(SpriteRigAsset before)
    {
        _rigUndo.Add(before);
        if (_rigUndo.Count > RigUndoSteps) _rigUndo.RemoveAt(0);
        _rigRedo.Clear();
    }

    /// <summary>Puts a changed rig in the place of the open one, as one undo step. The changes of one drag of <paramref name="field"/> undo together.</summary>
    private void EditRig(Func<SpriteRigAsset, SpriteRigAsset> change, string? field = null) => Try(() =>
    {
        // A change would overwrite what is in the file.
        if (_rigFile?.Error is { } error) throw new InvalidOperationException($"{_rigKey} cannot be read. {error}");
        var next = change(_rig!);
        if (ReferenceEquals(next, _rig)) return;
        if (field is null || field != _rigField) KeepRigUndo(_rig!);
        (_rig, _rigField, _rigUnsaved) = (next, field, true);
        ForgetLooseBones();
    });

    private void UndoRig(bool redo)
    {
        var (from, to) = redo ? (_rigRedo, _rigUndo) : (_rigUndo, _rigRedo);
        if (!Editing || from.Count == 0 || _rig is null || _rigDrag is not null) return;
        to.Add(_rig);
        (_rig, _rigUnsaved, _rigField) = (from[^1], true, null);
        from.RemoveAt(from.Count - 1);
        _rigMoved.Clear();
        _rigKeys.Clear();
        _rigVertex = -1;
    }

    /// <summary>Undo, Redo and Delete belong to the rig while its window has the keyboard.</summary>
    private bool HandleRigShortcuts()
    {
        if (!_rigFocused || _rig is null || ImGui.GetIO().WantTextInput) return false;
        if (ShortcutPressed(EditorCommand.Undo)) UndoRig(redo: false);
        else if (ShortcutPressed(EditorCommand.Redo)) UndoRig(redo: true);
        else if (Editing && ImGui.IsKeyPressed(ImGuiKey.Delete, repeat: false)) DeleteInRig();
        else return false;
        return true;
    }

    private void DeleteInRig()
    {
        if (_rigMode == RigMode.Animate && _rigKeys.Count > 0 && _rigClip is { } clip)
        {
            EditRig(rig => RigEditing.EditKeys(rig, clip, _rigKeys, null));
            _rigKeys.Clear();
        }
        else if (_rigMode == RigMode.Mesh && _rigVertex >= 0) ChangeRigMesh(mesh => RigEditing.RemoveVertex(mesh, _rigVertex), then: () => _rigVertex = -1);
        else if (_rigMode == RigMode.Bones && _rigBone is { } bone)
        {
            EditRig(rig => RigEditing.RemoveBone(rig, bone));
            if (_rig!.FindBone(bone) is null) _rigBone = null;
        }
    }

    private void DrawRigWindow()
    {
        if (_rigUnsaved && !_rigFile!.Changed && _rigDrag is null && !ImGui.IsAnyItemActive() && Time.UnscaledTotal >= _nextRigSave) Try(SaveRig);
        Try(SyncRig);
        _rigFocused = false;
        // One drag of a field is one step, and the next drag is another even when it is the same field of another bone.
        if (!ImGui.IsAnyItemActive()) _rigField = null;
        if (!_rigOpen) return;
        ImGui.SetNextWindowSize(new Vector2(1080, 680) * Scale, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(ImGui.GetIO().DisplaySize * .5f, ImGuiCond.FirstUseEver, new(.5f));
        if (_focusRig) ImGui.SetNextWindowFocus();
        _focusRig = false;
        var visible = EditorWidgets.BeginPanel(RigWindow, ref _rigOpen, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse, minimumWidth: 520);
        try
        {
            if (!visible) return;
            _rigFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
            DrawRigBar();
            if (_rig is not { } rig)
            {
                EditorWidgets.EmptyState("Choose a sprite rig above, or make one with New in Assets, or with Make a sprite rig on an image.");
                return;
            }
            var side = 290 * Scale;
            var room = ImGui.GetContentRegionAvail();
            var gap = ImGui.GetStyle().ItemSpacing;
            var sheet = _rigMode == RigMode.Animate ? MathF.Min(230 * Scale, room.Y * 0.42f) : 0;
            if (room.X < side + 100 * Scale || room.Y - sheet < 80 * Scale) return;
            ImGui.BeginGroup();
            var width = room.X - side - gap.X;
            DrawRigCanvas(rig, new(width, room.Y - (sheet > 0 ? sheet + gap.Y : 0)));
            if (sheet > 0)
            {
                if (ImGui.BeginChild("##rigSheet", new(width, sheet))) DrawRigDopesheet();
                ImGui.EndChild();
            }
            ImGui.EndGroup();
            ImGui.SameLine();
            if (ImGui.BeginChild("##rigSide", new(side, room.Y)))
            {
                ImGui.BeginDisabled(!Editing);
                DrawRigSide();
                ImGui.EndDisabled();
            }
            ImGui.EndChild();
        }
        finally { EditorWidgets.EndPanel(); }
    }

    private void DrawRigBar()
    {
        ImGui.SetNextItemWidth(230 * Scale);
        if (EditorWidgets.BeginCombo("##rigAsset", _rigKey ?? "Choose a sprite rig"))
        {
            foreach (var asset in _assetFiles.Where(ProjectAssets.IsSpriteRig))
                if (EditorWidgets.SelectionRow(asset, asset == _rigKey)) Try(() => OpenRig(asset));
            ImGui.EndCombo();
        }
        if (_rig is null) return;
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Undo2, "Undo in the rig", Editing && _rigUndo.Count > 0)) UndoRig(redo: false);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Redo2, "Redo in the rig", Editing && _rigRedo.Count > 0)) UndoRig(redo: true);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.LocateFixed, "Fit the character")) _rigZoom = 0;
        foreach (var (mode, icon, tip) in new[]
                 {
                     (RigMode.Bones, EditorIcon.Bone, "Bones and parts at rest: drag the ends of a bone, or an image of the selected part."),
                     (RigMode.Mesh, EditorIcon.VectorSquare, "The mesh of the selected part: drag a vertex, double-click to add one, Delete to remove it."),
                     (RigMode.Weights, EditorIcon.Paintbrush, "How much the selected bone moves each vertex: paint with the brush."),
                     (RigMode.Animate, EditorIcon.Film, "Pose the character and key it in a clip."),
                 })
        {
            ImGui.SameLine();
            if (EditorWidgets.Segment($"rigMode{mode}", icon, $"{mode}. {tip}", _rigMode == mode) && _rigMode != mode)
                (_rigMode, _rigVertex, _rigDrag) = (mode, -1, null);
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        EditorWidgets.ColoredText(Muted, $"{_rigMode}   {_rig.Bones.Length} bones, {_rig.Parts.Length} parts{(_rigUnsaved ? " *" : "")}");
    }

    // ---- Canvas ------------------------------------------------------------------------------------------------

    /// <summary>The character as the canvas shows it: at rest while its bones and meshes are made, posed otherwise.</summary>
    private AnimationPose RigPose(SpriteRigAsset rig) => _rigMode is RigMode.Bones or RigMode.Mesh ? RigEditing.Pose(rig, null, 0)
        : RigEditing.Pose(rig, _rigClip, _rigTime, _rigMoved);

    private SpriteRig? ShowRig(SpriteRigAsset rig, AnimationPose pose)
    {
        if (!RigImage.Show(rig.Texture, _assets)) return null;
        _rigStage ??= new Scene();
        _rigNode ??= _rigStage.Root.Add(new Node("Rig editor") { Components = new() { SpriteRig = new() } });
        var shown = _rigNode.Runtime.SpriteRig!;
        if (!ReferenceEquals(shown.Assigned, rig)) shown.Rig = rig;
        shown.Settings = shown.Settings with { Parts = RigEditing.ShownParts(rig, _rigMode == RigMode.Animate ? null : _rigPart, _rigSprite) };
        shown.Texture = RigImage.Texture;
        shown.Preview(pose);
        return shown.Refresh(_rigStage) ? shown : null;
    }

    private void DrawRigCanvas(SpriteRigAsset rig, Vector2 size)
    {
        if (_rigPlaying && _rigClip is { } playing && rig.FindClip(playing) is { Length: > 0 and var length } clip)
        {
            _rigTime += Time.UnscaledDelta;
            if (_rigTime > length) (_rigTime, _rigPlaying) = clip.Loop ? (_rigTime % length, true) : (length, false);
        }
        var pose = RigPose(rig);
        var shown = ShowRig(rig, pose);
        if (_rigZoom <= 0 || _rigFitted is { } fitted && fitted != size && _rigDrag is null)
        {
            _rigFitted = size;
            var bounds = shown?.Bounds ?? Aabb.Empty;
            foreach (var bone in rig.Bones)
            {
                var (head, tip) = RigEditing.Segment(rig, bone.Name);
                bounds = bounds.Encapsulate(new Vector3(head, 0)).Encapsulate(new Vector3(tip, 0));
            }
            var extent = Vector2.Max(new(bounds.Size.X, bounds.Size.Y), new(0.1f));
            _rigZoom = MathF.Max(1, MathF.Min((size.X - 60 * Scale) / extent.X, (size.Y - 60 * Scale) / extent.Y));
            _rigPan = size / 2 - new Vector2(bounds.Center.X, -bounds.Center.Y) * _rigZoom;
        }
        var min = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##rigCanvas", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        var (hovered, io) = (ImGui.IsItemHovered(), ImGui.GetIO());
        if (hovered && io.MouseWheel != 0)
        {
            var at = (io.MousePos - min - _rigPan) / _rigZoom;
            _rigZoom = Math.Clamp(_rigZoom * MathF.Pow(1.15f, io.MouseWheel), 1, 20000);
            _rigPan = io.MousePos - min - at * _rigZoom;
            _rigFitted = null;
        }
        Vector2 Screen(Vector2 point) => min + _rigPan + new Vector2(point.X, -point.Y) * _rigZoom;
        var pointer = (io.MousePos - min - _rigPan) / _rigZoom * new Vector2(1, -1);
        if (hovered && _rigDrag is null && (ImGui.IsMouseClicked(ImGuiMouseButton.Middle) || ImGui.IsMouseClicked(ImGuiMouseButton.Right))) _rigDrag = new(RigGrab.Pan, null, pointer, rig);
        else if (hovered && _rigDrag is null && Editing && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) GrabRig(rig, pose, shown, pointer);
        if (_rigDrag is { } drag) DragRig(drag, shown, pointer);
        // What the pointer changed shows at once.
        if (!ReferenceEquals(rig, _rig) || _rigDrag is not null)
        {
            rig = _rig!;
            pose = RigPose(rig);
            shown = ShowRig(rig, pose);
        }

        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(min, min + size, true);
        draw.AddRectFilled(min, min + size, ImGui.GetColorU32(EditorPalette.Color(Palette.Canvas)));
        var origin = Screen(Vector2.Zero);
        draw.AddLine(new(min.X, origin.Y), new(min.X + size.X, origin.Y), Color(new(1, 1, 1, 0.12f)));
        draw.AddLine(new(origin.X, min.Y), new(origin.X, min.Y + size.Y), Color(new(1, 1, 1, 0.12f)));
        if (shown is not null) DrawRigParts(draw, shown, Screen);
        if (_rigMode is RigMode.Mesh or RigMode.Weights && SelectedRigMesh(shown) is { } mesh) DrawRigMesh(draw, rig, shown!, mesh, Screen);
        DrawRigBones(draw, rig, pose, Screen, pointer, hovered);
        if (_rigMode == RigMode.Weights && hovered && _rigBone is not null)
            draw.AddCircle(io.MousePos, _rigBrush.Radius / rig.PixelsPerUnit * _rigZoom, Color(new(1, 1, 1, 0.8f)), 0, 1.5f * Scale);
        if (_rigDrag is { Grab: RigGrab.New } made) draw.AddLine(Screen(made.From), io.MousePos, Color(Accent), 3 * Scale);
        if (shown is null) draw.AddText(min + new Vector2(12 * Scale), Color(Muted), rig.Texture is null ? "Choose the image of the rig on the right." : "The parts show nothing yet.");
        draw.PopClipRect();
    }

    private void DrawRigParts(ImDrawListPtr draw, SpriteRig rig, Func<Vector2, Vector2> screen)
    {
        var chosen = _rigMode is RigMode.Mesh or RigMode.Weights && _rigPart is not null;
        foreach (var (mesh, tint, part) in rig.Shown)
        {
            var color = Color(tint with { W = tint.W * (chosen && rig.Rig!.Parts[part].Name != _rigPart ? 0.25f : 1) });
            var corners = Corners(rig, mesh, screen);
            for (var index = 0; index < mesh.Triangles.Length; index += 3)
            {
                var (a, b, c) = (mesh.Triangles[index], mesh.Triangles[index + 1], mesh.Triangles[index + 2]);
                // The fourth corner on the third makes the second triangle of the quad empty.
                draw.AddImageQuad(RigImage.Image, corners[a], corners[b], corners[c], corners[c], mesh.Uvs[a], mesh.Uvs[b], mesh.Uvs[c], mesh.Uvs[c], color);
            }
        }
    }

    private static Vector2[] Corners(SpriteRig rig, RigPartMesh mesh, Func<Vector2, Vector2> screen)
    {
        var corners = new Vector2[mesh.Positions.Length];
        for (var vertex = 0; vertex < corners.Length; vertex++)
            if (rig.Skin(mesh.Positions[vertex], mesh.Weights[vertex]) is var at) corners[vertex] = screen(new(at.X, at.Y));
        return corners;
    }

    /// <summary>The mesh of the selected part as it is shown.</summary>
    private RigPartMesh? SelectedRigMesh(SpriteRig? rig) =>
        rig?.Shown.FirstOrDefault(item => rig.Rig!.Parts[item.Part].Name == _rigPart) is { Mesh: { } mesh } ? mesh : null;

    private void DrawRigMesh(ImDrawListPtr draw, SpriteRigAsset rig, SpriteRig shown, RigPartMesh mesh, Func<Vector2, Vector2> screen)
    {
        var corners = Corners(shown, mesh, screen);
        var line = Color(new(1, 1, 1, _rigMode == RigMode.Mesh ? 0.5f : 0.25f));
        var bone = _rigBone is { } name && _rigMode == RigMode.Weights ? Array.FindIndex(rig.Bones, each => each.Name == name) : -1;
        for (var index = 0; index < mesh.Triangles.Length; index += 3)
        {
            var (a, b, c) = (mesh.Triangles[index], mesh.Triangles[index + 1], mesh.Triangles[index + 2]);
            if (bone >= 0 && (Weight(a) + Weight(b) + Weight(c)) / 3 is > 0.01f and var share) draw.AddTriangleFilled(corners[a], corners[b], corners[c], Color(WeightColor(share, 0.55f)));
            draw.AddTriangle(corners[a], corners[b], corners[c], line, Scale);
        }
        for (var vertex = 0; vertex < corners.Length; vertex++)
        {
            var chosen = _rigMode == RigMode.Mesh && vertex == _rigVertex;
            draw.AddCircleFilled(corners[vertex], (chosen ? 5 : 3) * Scale, Color(chosen ? Accent : bone >= 0 ? WeightColor(Weight(vertex), 1) : Vector4.One));
        }

        float Weight(int vertex)
        {
            var sum = 0f;
            for (var slot = 0; slot < 4; slot++)
                if (mesh.Weights[vertex].Joint(slot) == bone) sum += mesh.Weights[vertex].Weights[slot];
            return sum;
        }

        static Vector4 WeightColor(float weight, float alpha) => new(Vector3.Lerp(new(0.1f, 0.25f, 0.9f), new(1, 0.35f, 0.1f), weight), alpha);
    }

    private void DrawRigBones(ImDrawListPtr draw, SpriteRigAsset rig, AnimationPose pose, Func<Vector2, Vector2> screen, Vector2 pointer, bool hovered)
    {
        var over = hovered && _rigDrag is null && _rigMode != RigMode.Mesh ? RigBoneAt(rig, pose, pointer).Bone : null;
        for (var bone = 0; bone < rig.Bones.Length; bone++)
        {
            var place = RigEditing.Place(rig, pose, bone);
            var (head, tip) = (screen(place.Translation), screen(Vector2.Transform(new Vector2(rig.Bones[bone].Length, 0), place)));
            var name = rig.Bones[bone].Name;
            var color = Color(name == _rigBone ? Accent : name == over ? Vector4.One : new(1, 0.85f, 0.35f, _rigMode == RigMode.Mesh ? 0.35f : 0.9f));
            var across = tip - head is var along && along.Length() > 1 ? new Vector2(-along.Y, along.X) / along.Length() * MathF.Min(6 * Scale, along.Length() * 0.12f) : Vector2.Zero;
            var middle = head + (tip - head) * 0.18f;
            draw.AddQuad(head, middle + across, tip, middle - across, color, 1.5f * Scale);
            draw.AddCircleFilled(head, 3.5f * Scale, color);
            if (name == _rigBone || name == over) draw.AddText(tip + new Vector2(8, -8) * Scale, color, name);
            if (name == _rigBone && _rigMode is (RigMode.Bones or RigMode.Animate)) draw.AddCircle(tip, 5 * Scale, color, 0, 2 * Scale);
        }
    }

    // ---- Pointer -----------------------------------------------------------------------------------------------

    /// <summary>The bone at a point: an end within reach, or its line. The selected bone goes first.</summary>
    private (string? Bone, RigGrab Grab) RigBoneAt(SpriteRigAsset rig, AnimationPose pose, Vector2 at)
    {
        var reach = 8 * Scale / _rigZoom;
        (string? Bone, RigGrab Grab, float Away) best = (null, RigGrab.None, reach);
        for (var bone = 0; bone < rig.Bones.Length; bone++)
        {
            var place = RigEditing.Place(rig, pose, bone);
            var (head, tip) = (place.Translation, Vector2.Transform(new Vector2(rig.Bones[bone].Length, 0), place));
            var name = rig.Bones[bone].Name;
            // Where a bone ends the next starts: the tip wins there, for it turns the bone.
            var bonus = name == _rigBone ? 0.4f : 1;
            Try(RigGrab.Tip, Vector2.Distance(at, tip) * 0.8f * bonus);
            Try(RigGrab.Head, Vector2.Distance(at, head) * bonus);
            Try(RigGrab.Body, (SpriteOutline.DistanceToSegment(at, head, tip) + reach * 0.5f) * bonus);

            void Try(RigGrab grab, float away) { if (away < best.Away) best = (name, grab, away); }
        }
        return (best.Bone, best.Grab);
    }

    private void GrabRig(SpriteRigAsset rig, AnimationPose pose, SpriteRig? shown, Vector2 at)
    {
        (_rigPlaying, _rigField) = (false, null);
        switch (_rigMode)
        {
            case RigMode.Bones when _rigAdd:
                _rigDrag = new(RigGrab.New, _rigBone, at, rig);
                return;
            case RigMode.Mesh:
                if (SelectedRigMesh(shown) is not { } mesh || SelectedMesh() is null) break;
                var corners = Corners(shown!, mesh, static point => point);
                var near = Enumerable.Range(0, corners.Length).MinBy(vertex => Vector2.DistanceSquared(corners[vertex], at));
                if (Vector2.Distance(corners[near], at) <= 8 * Scale / _rigZoom) (_rigVertex, _rigDrag) = (near, new(RigGrab.Vertex, null, at, rig));
                else if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && RigPixel(mesh, at) is { } pixel)
                    ChangeRigMesh(old => RigEditing.AddVertex(old, pixel), then: () => _rigVertex = SelectedMesh()!.Vertices.Length - 1);
                else _rigVertex = -1;
                return;
            case RigMode.Weights when _rigBone is not null && SelectedRigMesh(shown) is not null && !ImGui.GetIO().KeyCtrl:
                _rigDrag = new(RigGrab.Paint, _rigBone, at, rig);
                return;
        }
        var (bone, grab) = _rigMode == RigMode.Mesh ? default : RigBoneAt(rig, pose, at);
        if (bone is not null)
        {
            _rigBone = bone;
            if (_rigMode != RigMode.Weights) _rigDrag = new(grab, bone, at, rig) { Loose = _rigMoved.TryGetValue(bone, out var loose) ? loose : null };
            return;
        }
        var part = shown?.Pick(new Ray(new(at, 10), -Vector3.UnitZ), 100) ?? -1;
        var picked = part < 0 ? null : rig.Parts[part].Name;
        if (_rigMode == RigMode.Bones && picked is not null && picked == _rigPart) _rigDrag = new(RigGrab.Part, picked, at, rig);
        if (picked != _rigPart) (_rigPart, _rigSprite, _rigVertex) = (picked, null, -1);
        if (picked is null) _rigBone = null;
    }

    private void DragRig(RigDrag drag, SpriteRig? shown, Vector2 at)
    {
        if (drag.Grab == RigGrab.Pan)
        {
            _rigPan += ImGui.GetIO().MouseDelta;
            _rigFitted = null;
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Middle) && !ImGui.IsMouseDown(ImGuiMouseButton.Right)) _rigDrag = null;
            return;
        }
        var moved = at - drag.From;
        drag.Moved |= moved.Length() * _rigZoom > 3 * Scale || drag.Grab == RigGrab.Paint;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, repeat: false))
        {
            (_rig, _rigDrag) = (drag.Before, null);
            if (_rigMode != RigMode.Animate || drag.Bone is not { } held) return;
            if (drag.Loose is { } loose) _rigMoved[held] = loose;
            else _rigMoved.Remove(held);
            return;
        }
        if (drag.Moved) Try(() => MoveRig(drag, shown, at, moved));
        if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) return;
        _rigDrag = null;
        if (_rigMode == RigMode.Animate)
        {
            if (drag.Moved && _rigAutoKey && drag.Bone is { } posed) KeyRigBones([posed], drag.Grab == RigGrab.Head ? RigTrack.Position : RigTrack.Rotation);
            return;
        }
        if (ReferenceEquals(_rig, drag.Before)) return;
        KeepRigUndo(drag.Before);
        (_rigUnsaved, _rigField) = (true, null);
    }

    private void MoveRig(RigDrag drag, SpriteRig? shown, Vector2 at, Vector2 moved)
    {
        var before = drag.Before;
        switch (drag.Grab)
        {
            case RigGrab.New:
                if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) break;
                var name = RigEditing.FreeName("Bone", before.Bones.Select(bone => bone.Name));
                _rig = RigEditing.AddBone(before, name, _rigBone, drag.From, at);
                _rigBone = name;
                break;
            case RigGrab.Part:
                _rig = RigEditing.SetSprite(before, drag.Bone!, ShownSprite(before)!, sprite =>
                {
                    var above = before.RestPose()[RigEditing.BoneIndex(before, before.FindPart(drag.Bone!)!.Bone)];
                    return Matrix3x2.Invert(above, out var inverse) ? sprite with { Position = sprite.Position + Vector2.TransformNormal(moved, inverse) } : sprite;
                });
                break;
            case RigGrab.Vertex when SelectedRigMesh(shown) is { } mesh && RigPixel(mesh, at, inside: false) is { } pixel:
                // From one frame to the next, so that a vertex stops at an edge and slides along with the pointer.
                _rig = _rig!.WithMesh(_rigPart!, RigEditing.MoveVertex(SelectedMesh()!, _rigVertex, pixel), ShownSprite(_rig!));
                break;
            case RigGrab.Paint when _rigBone is { } painted && Time.UnscaledTotal - drag.Dabbed > 1 / 30.0 && SelectedRigMesh(shown) is { } skin && PaintPixel(shown!, skin, at) is { } center:
                drag.Dabbed = Time.UnscaledTotal;
                if (SelectedMesh() is { } canvas)
                    _rig = _rig!.WithMesh(_rigPart!, RigMeshes.Paint(canvas, _rig!.FindPart(_rigPart!)!.Bone, painted, center, _rigBrush.Radius, _rigBrush.Strength, _rigBrush.Kind), ShownSprite(_rig!));
                break;
            case RigGrab.Head or RigGrab.Tip or RigGrab.Body when _rigMode == RigMode.Animate:
                var pose = RigEditing.Pose(before, _rigClip, _rigTime, _rigMoved);
                _rigMoved[drag.Bone!] = RigEditing.Aim(before, pose, drag.Bone!, at, head: drag.Grab == RigGrab.Head);
                break;
            case RigGrab.Head or RigGrab.Tip or RigGrab.Body:
                var (head, tip) = RigEditing.Segment(before, drag.Bone!);
                _rig = RigEditing.PlaceBone(before, drag.Bone!, drag.Grab == RigGrab.Tip ? head : head + moved, drag.Grab == RigGrab.Head ? tip : tip + moved, _rigKeep);
                break;
        }
    }

    /// <summary>The sprite of the selected part that the canvas shows and the tools change. Null when the part shows nothing at rest and none was chosen.</summary>
    private string? ShownSprite(SpriteRigAsset rig) => _rigSprite ?? rig.FindPart(_rigPart!)?.Sprite;

    private RigMesh2D? SelectedMesh() => _rig is { } rig && _rigPart is { } part && ShownSprite(rig) is { } sprite && rig.FindPart(part) is not null ? RigEditing.SpriteOf(rig, part, sprite).Mesh : null;

    private void ChangeRigMesh(Func<RigMesh2D, RigMesh2D> change, Action? then = null)
    {
        if (SelectedMesh() is not { } mesh) return;
        EditRig(rig => change(mesh) is var next && ReferenceEquals(next, mesh) ? rig : rig.WithMesh(_rigPart!, next, ShownSprite(rig)));
        if (!ReferenceEquals(SelectedMesh(), mesh)) then?.Invoke();
    }

    /// <summary>The pixel of the region at a point of the rig at rest. Null outside the region when <paramref name="inside"/> is asked.</summary>
    private static Vector2? RigPixel(RigPartMesh mesh, Vector2 at, bool inside = true)
    {
        if (!Matrix3x2.Invert(mesh.ToRig, out var inverse)) return null;
        var pixel = Vector2.Transform(at, inverse);
        var edge = new Vector2(mesh.Region.Width, mesh.Region.Height);
        if (inside && Vector2.Clamp(pixel, new(-8), edge + new Vector2(8)) != pixel) return null;
        pixel = Vector2.Clamp(pixel, Vector2.Zero, edge);
        return new(MathF.Round(pixel.X, 1), MathF.Round(pixel.Y, 1));
    }

    /// <summary>As <see cref="RigPixel"/> for the mesh as it is bent now: by the triangle under the pointer, or the nearest vertex.</summary>
    private static Vector2? PaintPixel(SpriteRig shown, RigPartMesh mesh, Vector2 at)
    {
        if (!Matrix3x2.Invert(mesh.ToRig, out var inverse)) return null;
        var corners = Corners(shown, mesh, static point => point);
        for (var index = 0; index < mesh.Triangles.Length; index += 3)
        {
            var (a, b, c) = (mesh.Triangles[index], mesh.Triangles[index + 1], mesh.Triangles[index + 2]);
            var whole = RigPartMesh.Cross(corners[b] - corners[a], corners[c] - corners[a]);
            if (whole == 0) continue;
            var (v, w) = (RigPartMesh.Cross(at - corners[a], corners[c] - corners[a]) / whole, RigPartMesh.Cross(corners[b] - corners[a], at - corners[a]) / whole);
            if (v >= 0 && w >= 0 && v + w <= 1)
                return Vector2.Transform(mesh.Positions[a] + (mesh.Positions[b] - mesh.Positions[a]) * v + (mesh.Positions[c] - mesh.Positions[a]) * w, inverse);
        }
        var near = Enumerable.Range(0, corners.Length).MinBy(vertex => Vector2.DistanceSquared(corners[vertex], at));
        return Vector2.Transform(mesh.Positions[near] + at - corners[near], inverse);
    }

    // ---- Side --------------------------------------------------------------------------------------------------

    private void DrawRigSide()
    {
        // The bar may have opened another one.
        var rig = _rig!;
        if (_rigBone is { } gone && rig.FindBone(gone) is null) _rigBone = null;
        if (_rigPart is { } lost && rig.FindPart(lost) is null) _rigPart = null;
        if (_rigClip is null || rig.FindClip(_rigClip) is null) _rigClip = rig.Clips.FirstOrDefault()?.Name;
        switch (_rigMode)
        {
            case RigMode.Bones:
                DrawRigImages(rig);
                DrawRigBoneSettings();
                DrawRigPartSettings();
                break;
            case RigMode.Mesh: DrawRigMeshSettings(); break;
            case RigMode.Weights: DrawRigWeightSettings(); break;
            default: DrawRigClipSettings(); break;
        }
        rig = _rig!;
        EditorWidgets.Section(EditorIcon.Bone, "Bones");
        DrawBoneTree(rig, null, 0);
        EditorWidgets.Section(EditorIcon.Layers, "Parts, front first");
        for (var index = rig.Parts.Length - 1; index >= 0; index--)
        {
            var name = rig.Parts[index].Name;
            if (EditorWidgets.SelectionRow($"{name}##rigPart{index}", name == _rigPart)) (_rigPart, _rigSprite, _rigVertex) = (name, null, -1);
        }
    }

    private void DrawBoneTree(SpriteRigAsset rig, string? parent, int depth)
    {
        foreach (var bone in rig.Bones.Where(bone => bone.Parent == parent))
        {
            ImGui.Indent(depth * 12 * Scale + 0.01f);
            if (EditorWidgets.SelectionRow($"{bone.Name}##rigBone", bone.Name == _rigBone)) _rigBone = bone.Name;
            ImGui.Unindent(depth * 12 * Scale + 0.01f);
            DrawBoneTree(rig, bone.Name, depth + 1);
        }
    }

    private void DrawRigImages(SpriteRigAsset rig)
    {
        EditorWidgets.Section(EditorIcon.Image, "Image");
        foreach (var (label, value, set) in new (string, string?, Func<SpriteRigAsset, string?, SpriteRigAsset>)[]
                 {
                     ("Texture", rig.Texture, static (each, key) => each with { Texture = key }), ("Normal map", rig.NormalMap, static (each, key) => each with { NormalMap = key }),
                     ("Emission map", rig.EmissionMap, static (each, key) => each with { EmissionMap = key }),
                 })
        {
            var key = value;
            if (AssetCombo(label, "None", ref key, hdr: false)) EditRig(each => set(each, key));
        }
        var density = rig.PixelsPerUnit;
        if (EditorWidgets.DragFloat("Pixels per unit", ref density, 1, 1, 10000)) EditRig(each => each with { PixelsPerUnit = MathF.Max(1, density) }, "density");
    }

    private void DrawRigBoneSettings()
    {
        EditorWidgets.Section(EditorIcon.Bone, _rigBone ?? "Bone");
        EditorWidgets.CheckProperty("Draw new bones", ref _rigAdd);
        ImGui.SetItemTooltip("Drag over the canvas to add a bone below the selected one.");
        EditorWidgets.CheckProperty("Keep images in place", ref _rigKeep);
        ImGui.SetItemTooltip("Moving a bone leaves the images on it and the bones below it where they are. Off, they go with it.");
        if (_rigBone is not { } name || _rig!.FindBone(name) is not { } bone) return;
        var title = name;
        if (CommitText("Name", ref title) && title.Trim() is { Length: > 0 } typed && typed != name)
        {
            var posed = _rigMoved.TryGetValue(name, out var loose);
            EditRig(rig => RigEditing.RenameBone(rig, name, typed));
            if (_rig!.FindBone(typed) is not null) _rigBone = typed;
            if (posed && _rig.FindBone(name) is null) _rigMoved[typed] = loose;
            return;
        }
        var parent = bone.Parent;
        if (NameCombo("Hangs from", "Nothing", ref parent, _rig.Bones.Select(each => each.Name).Where(each => each != name))) EditRig(rig => RigEditing.Reparent(rig, name, parent));
        var (position, angle, scale, length) = (bone.Position, bone.Rotation, bone.Scale, bone.Length);
        if (EditorWidgets.DragFloat2("Position", ref position, 0.005f)) Set(bone with { Position = position }, "position");
        if (EditorWidgets.DragFloat("Rotation (°)", ref angle, 0.5f)) Set(bone with { Rotation = angle }, "rotation");
        if (EditorWidgets.DragFloat2("Scale", ref scale, 0.01f)) Set(bone with { Scale = scale }, "scale");
        if (EditorWidgets.DragFloat("Length", ref length, 0.005f, 0, 1000)) Set(bone with { Length = MathF.Max(0, length) }, "length");
        if (_rig.Bones.Length > 1 && EditorWidgets.Action("Remove bone", EditorTone.Danger)) DeleteInRig();

        void Set(RigBone2D changed, string field) => EditRig(rig => RigEditing.SetBone(rig, name, changed, _rigKeep), "bone " + field);
    }

    private void DrawRigPartSettings()
    {
        EditorWidgets.Section(EditorIcon.Layers, _rigPart ?? "Part");
        if (RigPicture?.Sheet is { } sheet)
        {
            string? region = null;
            if (NameCombo("Add a part of", "Choose a region", ref region, sheet.Regions.Select(each => each.Name)) && region is not null)
            {
                var added = RigEditing.FreeName(region.Split('/')[^1], _rig!.Parts.Select(part => part.Name));
                EditRig(rig => RigEditing.AddPart(rig, added, _rigBone ?? rig.Bones[0].Name, region, RigEditing.Segment(rig, _rigBone ?? rig.Bones[0].Name).Head, 0));
                (_rigPart, _rigSprite) = (added, null);
            }
        }
        else if (RigPicture?.Texture is not null && EditorWidgets.Action("Add the whole image"))
        {
            var added = RigEditing.FreeName("Body", _rig!.Parts.Select(part => part.Name));
            EditRig(rig => RigEditing.AddPart(rig, added, _rigBone ?? rig.Bones[0].Name, null, Vector2.Zero, 0));
            _rigPart = added;
        }
        if (_rigPart is not { } name || _rig!.FindPart(name) is not { } found) return;
        var title = name;
        if (CommitText("Name", ref title) && title.Trim() is { Length: > 0 } typed && typed != name)
        {
            EditRig(rig => RigEditing.SetPart(rig, name, part => part with { Name = typed }));
            if (_rig!.FindPart(typed) is not null) _rigPart = typed;
            return;
        }
        string? on = found.Bone;
        if (NameCombo("Bone", null, ref on, _rig.Bones.Select(bone => bone.Name)) && on is not null) EditRig(rig => RigEditing.AttachPart(rig, name, on));
        var shows = found.Sprite;
        if (NameCombo("Shows at rest", "Nothing", ref shows, SpritesOf(found))) EditRig(rig => RigEditing.SetPart(rig, name, part => part with { Sprite = shows }));
        var own = found.Order is not null;
        if (EditorWidgets.CheckProperty("Own order", ref own)) EditRig(rig => RigEditing.SetPart(rig, name, part => part with { Order = own ? RigEditing.PartIndex(rig, name) : null }));
        ImGui.SetItemTooltip("Without it a part is drawn at its place in the list.");
        if (_rig!.FindPart(name)?.Order is { } order && EditorWidgets.DragInt("Order", ref order, 0.1f)) EditRig(rig => RigEditing.SetPart(rig, name, part => part with { Order = order }), "order");
        if (EditorWidgets.Action("Forward")) EditRig(rig => RigEditing.MovePart(rig, name, 1));
        ImGui.SameLine();
        if (EditorWidgets.Action("Backward")) EditRig(rig => RigEditing.MovePart(rig, name, -1));
        DrawRigSpriteChoice(name);
        if (ShownSprite(_rig!) is { Length: > 0 } sprite)
        {
            var placed = RigEditing.SpriteOf(_rig!, name, sprite);
            var (position, angle, scale) = (placed.Position, placed.Rotation, placed.Scale);
            if (EditorWidgets.DragFloat2("Image position", ref position, 0.005f)) Place(each => each with { Position = position }, "position");
            if (EditorWidgets.DragFloat("Image rotation (°)", ref angle, 0.5f)) Place(each => each with { Rotation = angle }, "rotation");
            if (EditorWidgets.DragFloat2("Image scale", ref scale, 0.01f)) Place(each => each with { Scale = scale }, "scale");

            void Place(Func<RigSprite2D, RigSprite2D> change, string field) => EditRig(rig => RigEditing.SetSprite(rig, name, sprite, change), "image " + field);
        }
        if (EditorWidgets.Action("Remove part", EditorTone.Danger))
        {
            EditRig(rig => RigEditing.RemovePart(rig, name));
            _rigPart = null;
        }
    }

    private string[] SpritesOf(RigPart2D part) => [.. part.Sprites.Select(sprite => sprite.Key).Union(RigPicture?.Sheet?.Regions.Select(region => region.Name) ?? [])];

    /// <summary>Which sprite of the part to place, mesh and weigh: the one at rest, or another it can swap to.</summary>
    private void DrawRigSpriteChoice(string part)
    {
        if (_rig!.FindPart(part) is not { Sprites.Length: > 0 } found || found is { Sprites.Length: 1, Sprite: not null }) return;
        var sprite = _rigSprite;
        if (NameCombo("Edit image", found.Sprite is null ? "None" : "The one at rest", ref sprite, found.Sprites.Select(each => each.Key))) (_rigSprite, _rigVertex) = (sprite, -1);
    }

    /// <summary>Whether there is an image to work on, after offering those of the part. Says what is missing otherwise.</summary>
    private bool RigImageChosen()
    {
        if (_rigPart is { } part) DrawRigSpriteChoice(part);
        if (_rigPart is not null && ShownSprite(_rig!) is not null) return true;
        EditorWidgets.EmptyState(_rigPart is null ? "Choose a part: click it, or pick it below." : "This part shows nothing at rest. Choose the image to edit.");
        return false;
    }

    private void DrawRigMeshSettings()
    {
        EditorWidgets.Section(EditorIcon.VectorSquare, "Mesh");
        if (!RigImageChosen()) return;
        var mesh = SelectedMesh();
        EditorWidgets.WrappedText(mesh is null ? "No mesh: the image is stiff on its bone." : $"{mesh.Vertices.Length} vertices, {mesh.Triangles.Length / 3} triangles, {mesh.Weights.Length} bones");
        var (spacing, padding, falloff) = _rigMesh;
        if (EditorWidgets.DragFloat("Spacing (px)", ref spacing, 0.2f, 2, 256)) _rigMesh.Spacing = Math.Clamp(spacing, 2, 256);
        if (EditorWidgets.DragInt("Padding (px)", ref padding, 0.1f, 0, 32)) _rigMesh.Padding = Math.Clamp(padding, 0, 32);
        DrawRigBinding(falloff);
        if (EditorWidgets.Action(mesh is null ? "Generate mesh" : "Generate again", EditorTone.Primary)) Try(() =>
        {
            var (mask, sheet) = RigEditing.Image(_assets, _rig!.Texture ?? throw new InvalidOperationException("Choose the image of the rig first."));
            EditRig(rig => RigEditing.GenerateMesh(rig, _rigPart!, ShownSprite(rig), mask, sheet, _rigMesh.Spacing, _rigMesh.Padding, [.. _rigBinding.Where(bone => rig.FindBone(bone) is not null)], _rigMesh.Falloff));
            _rigVertex = -1;
        });
        ImGui.SetItemTooltip("A mesh around the visible pixels, with vertices inside to bend at, and automatic weights.");
        if (mesh is null) return;
        if (_rigVertex >= 0 && EditorWidgets.Action("Remove vertex")) DeleteInRig();
        if (EditorWidgets.Action("Remove mesh", EditorTone.Danger)) EditRig(rig => rig.WithMesh(_rigPart!, null, ShownSprite(rig)));
        ImGui.TextWrapped("Drag a vertex to move it. Double-click to add one. Delete removes the selected one.");
    }

    private const string OwnBones = "Its own bones";

    /// <summary>The bones that the automatic weights choose from.</summary>
    private void DrawRigBinding(float falloff)
    {
        if (EditorWidgets.DragFloat("Falloff", ref falloff, 0.005f, 0, 100)) _rigMesh.Falloff = MathF.Max(0, falloff);
        ImGui.SetItemTooltip("World units over which the weights go from one bone to the next. 0 takes a third of the bones' length.");
        _rigBinding.RemoveWhere(bone => _rig!.FindBone(bone) is null);
        if (!EditorWidgets.BeginCombo("Bends with", _rigBinding.Count == 0 ? OwnBones : string.Join(", ", _rigBinding))) return;
        // Its bone and those below, up to the bones that carry other parts.
        if (EditorWidgets.SelectionRow(OwnBones, _rigBinding.Count == 0)) _rigBinding.Clear();
        foreach (var bone in _rig!.Bones)
        {
            var chosen = _rigBinding.Contains(bone.Name);
            if (!EditorWidgets.CheckProperty(bone.Name, ref chosen)) continue;
            if (chosen) _rigBinding.Add(bone.Name);
            else _rigBinding.Remove(bone.Name);
        }
        ImGui.EndCombo();
    }

    private void DrawRigWeightSettings()
    {
        EditorWidgets.Section(EditorIcon.Paintbrush, "Weights");
        if (!RigImageChosen()) return;
        if (SelectedMesh() is not { } mesh)
        {
            EditorWidgets.EmptyState("This image has no mesh. Generate one in Mesh.");
            return;
        }
        EditorWidgets.WrappedText(_rigBone is null ? "Choose the bone to paint: pick it below, or Ctrl+click it." : $"Painting {_rigBone}, which moves {mesh.Weights.FirstOrDefault(own => own.Bone == _rigBone)?.Values.Count(value => value > 0) ?? 0} vertices.");
        EnumCombo("Brush", ref _rigBrush.Kind);
        if (EditorWidgets.DragFloat("Radius (px)", ref _rigBrush.Radius, 0.25f, 1, 1000)) _rigBrush.Radius = MathF.Max(1, _rigBrush.Radius);
        if (EditorWidgets.SliderFloat("Strength", ref _rigBrush.Strength, 0, 1)) _rigBrush.Strength = Math.Clamp(_rigBrush.Strength, 0, 1);
        DrawRigBinding(_rigMesh.Falloff);
        if (EditorWidgets.Action("Automatic weights"))
            EditRig(rig => RigPicture is { } picture ? rig.AutoWeights(_rigPart!, picture.Sheet, picture.Size, [.. _rigBinding], _rigMesh.Falloff, ShownSprite(rig))
                : throw new InvalidOperationException("Choose the image of the rig first."));
        var bones = string.Join("\n", mesh.Weights.Select(own => $"{own.Bone}: {own.Values.Sum() / mesh.Vertices.Length:P0}"));
        if (bones.Length > 0) ImGui.TextUnformatted(bones);
        ImGui.TextWrapped("The canvas shows the pose of Animate, to see the weights at work.");
    }
}
