using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>The Sprite slicer: cuts an image into regions with a grid, around its islands or by hand, and sets their pivots and borders.</summary>
internal sealed partial class EditorApp
{
    /// <param name="Saved">The name the region has in the import settings, for the clips that use it. Null for a new one.</param>
    private sealed record SlicerRegion(SpriteRegion Region, string? Saved);

    private enum SlicerPart { Body, Side, Pivot, Border, New, Pan }

    /// <param name="A">For a side or corner, -1 left, 1 right; for a border, its index in left, top, right, bottom.</param>
    /// <param name="From">The pixel the pointer took it at.</param>
    private sealed record SlicerDrag(SlicerPart Part, int Index, int A, int B, Vector2 From, SlicerRegion[] Before);

    private bool _slicerOpen;
    private bool _slicerFocused, _focusSlicer;
    private string? _slicerKey;
    private SlicerRegion[] _slicerRegions = [];
    private SlicerRegion[] _slicerSaved = [];
    private readonly HashSet<int> _slicerSelection = [];
    private readonly Stack<SlicerRegion[]> _slicerUndo = [];
    private readonly Stack<SlicerRegion[]> _slicerRedo = [];
    private SlicerDrag? _slicerDrag;
    /// <summary>Screen pixels per image pixel, 0 until the image is first fitted into the window.</summary>
    private float _slicerZoom;
    private Vector2 _slicerPan;
    private SliceMode _sliceMode = SliceMode.Automatic;
    private SpriteImport _sliceGrid = new() { CellWidth = 16, CellHeight = 16 };
    private (int Threshold, int Minimum, int Gap) _sliceAuto = (0, 2, 0);
    private string _slicePrefix = "";
    private string? _slicerField;

    private enum SliceMode { Automatic, Grid }

    private TilePalette SlicerImage => field ??= Own(new TilePalette(Device, Ui));

    private bool SlicerDirty => !ReferenceEquals(_slicerRegions, _slicerSaved) && !_slicerRegions.SequenceEqual(_slicerSaved);

    private void OpenSlicer(string key)
    {
        _slicerOpen = _focusSlicer = true;
        // Edits of an image that is gone have nowhere to go.
        if (_slicerKey is { } open && open != key && SlicerDirty && File.Exists(_assets.TextureFile(open)))
            throw new InvalidOperationException($"Apply or revert the regions of {open} in the Sprite slicer first.");
        if (_slicerKey == key && SlicerDirty) return;
        ReadSlicer(key);
        _slicePrefix = Path.GetFileNameWithoutExtension(key) + "_";
        _slicerZoom = 0;
    }

    private void ReadSlicer(string key)
    {
        _slicerRegions = _slicerSaved = [.. SpriteSlicer.Regions(_assets, key).Select(region => new SlicerRegion(region, region.Name))];
        _slicerKey = key;
        _slicerSelection.Clear();
        _slicerUndo.Clear();
        _slicerRedo.Clear();
        _slicerDrag = null;
        SlicerImage.Invalidate();
    }

    /// <summary>Goes back to the saved regions, or closes the image when its file is gone.</summary>
    private void RevertSlicer(string key)
    {
        if (File.Exists(_assets.TextureFile(key))) ReadSlicer(key);
        else
        {
            (_slicerKey, _slicerOpen, _slicerDrag) = (null, false, null);
            _slicerRegions = _slicerSaved = [];
            _slicerSelection.Clear();
            _slicerUndo.Clear();
            _slicerRedo.Clear();
        }
    }

    /// <summary>Follows a change of the project's files: the picture always, the regions unless they hold edits.</summary>
    private void RefreshSlicer()
    {
        SlicerImage.Invalidate();
        if (_slicerKey is not { } key || !_slicerOpen || SlicerDirty) return;
        if (!File.Exists(_assets.TextureFile(key)) || !SpriteSlicer.Regions(_assets, key).SequenceEqual(_slicerSaved.Select(each => each.Region))) RevertSlicer(key);
    }

    private void EditSlicer(SlicerRegion[] next, SlicerRegion[]? before = null)
    {
        _slicerUndo.Push(before ?? _slicerRegions);
        _slicerRedo.Clear();
        _slicerRegions = next;
        _slicerSelection.RemoveWhere(index => index >= next.Length);
    }

    private void StepSlicer(Stack<SlicerRegion[]> from, Stack<SlicerRegion[]> to)
    {
        if (from.Count == 0) return;
        to.Push(_slicerRegions);
        _slicerRegions = from.Pop();
        _slicerSelection.RemoveWhere(index => index >= _slicerRegions.Length);
    }

    /// <summary>Undo, Redo and Delete belong to the slicer while it has the keyboard.</summary>
    private bool HandleSlicerShortcuts()
    {
        if (!_slicerFocused || ImGui.GetIO().WantTextInput) return false;
        if (ShortcutPressed(EditorCommand.Undo)) StepSlicer(_slicerUndo, _slicerRedo);
        else if (ShortcutPressed(EditorCommand.Redo)) StepSlicer(_slicerRedo, _slicerUndo);
        else if (ImGui.IsKeyPressed(ImGuiKey.Delete, repeat: false)) RemoveSlicerRegions();
        else return false;
        return true;
    }

    private void RemoveSlicerRegions()
    {
        if (_slicerSelection.Count == 0 || ProjectAssets.IsAtlas(_slicerKey!)) return;
        EditSlicer([.. _slicerRegions.Where((_, index) => !_slicerSelection.Contains(index))]);
        _slicerSelection.Clear();
    }

    private void DrawSlicer()
    {
        _slicerFocused = false;
        if (!_slicerOpen || _slicerKey is not { } key) return;
        ImGui.SetNextWindowSize(new Vector2(900, 600) * Scale, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(ImGui.GetIO().DisplaySize / 2, ImGuiCond.FirstUseEver, new(0.5f));
        if (_focusSlicer) ImGui.SetNextWindowFocus();
        _focusSlicer = false;
        var visible = EditorWidgets.BeginPanel("Sprite slicer", ref _slicerOpen, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        try
        {
            if (!visible) return;
            _slicerFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
            var atlas = ProjectAssets.IsAtlas(key);
            var shown = SlicerImage.Show(key, _assets, source: !atlas);
            // Revert has to stay in reach when the image is gone.
            DrawSlicerBar(key);
            if (!shown)
            {
                EditorWidgets.EmptyState("The image cannot be shown.");
                return;
            }
            var side = 270 * Scale;
            var room = ImGui.GetContentRegionAvail();
            if (room.X < side + 80 * Scale || room.Y < 60 * Scale) return;
            DrawSlicerCanvas(new(room.X - side - ImGui.GetStyle().ItemSpacing.X, room.Y), atlas);
            ImGui.SameLine();
            if (ImGui.BeginChild("##slicerSide", new(side, room.Y))) DrawSlicerSide(key, atlas);
            ImGui.EndChild();
        }
        finally { EditorWidgets.EndPanel(); }
    }

    private void DrawSlicerBar(string key)
    {
        if (EditorWidgets.IconButton(EditorIcon.Undo2, "Undo in the slicer", _slicerUndo.Count > 0)) StepSlicer(_slicerUndo, _slicerRedo);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Redo2, "Redo in the slicer", _slicerRedo.Count > 0)) StepSlicer(_slicerRedo, _slicerUndo);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.LocateFixed, "Fit the image")) _slicerZoom = 0;
        ImGui.SameLine();
        ImGui.BeginDisabled(!SlicerDirty || !Editing);
        if (EditorWidgets.Action("Apply", EditorTone.Primary)) Try(ApplySlicer);
        ImGui.SameLine();
        if (EditorWidgets.Action("Revert")) Try(() => RevertSlicer(key));
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        EditorWidgets.ColoredText(Muted, $"{key}{(SlicerDirty ? " *" : "")}   {SlicerImage.Size.X:0} x {SlicerImage.Size.Y:0}   {_slicerRegions.Length} regions");
    }

    private void ApplySlicer()
    {
        var key = _slicerKey!;
        var regions = _slicerRegions.Select(each => each.Region).ToArray();
        var renamed = _slicerRegions.Where(each => each.Saved is not null && each.Saved != each.Region.Name).ToDictionary(each => each.Saved!, each => each.Region.Name);
        if (!ProjectAssets.IsAtlas(key)) _ = new SpriteSheet((int)SlicerImage.Size.X, (int)SlicerImage.Size.Y, regions);
        using (_project.Lock()) SpriteSlicer.Save(_assets, key, regions, renamed);
        _slicerRegions = _slicerSaved = [.. regions.Select(region => new SlicerRegion(region, region.Name))];
        // Steps from before the save do not know which of their regions are saved, nor under which names.
        _slicerUndo.Clear();
        _slicerRedo.Clear();
        if (_selectedAsset == key)
        {
            // What else the drafts hold may not be saved yet.
            if (_atlasDraft is { } atlas)
            {
                _atlasDraft = atlas with { Sprites = _assets.ReadAtlas(key).Sprites };
                _atlas.Rebase(_assets.ReadAtlas(key));
            }
            else if (_importDraft is { } draft)
            {
                _importDraft = draft with { Sprites = draft.Sprites is { } sprites ? SpriteSlicer.WithRegions(sprites, regions, renamed) : _assets.ImportSettings(key).Sprites };
                _import.Rebase(_assets.ImportSettings(key));
            }
        }
        RefreshAssetResources();
        Report($"Saved {regions.Length} regions of {key}");
    }

    private void DrawSlicerCanvas(Vector2 size, bool atlas)
    {
        var image = SlicerImage.Size;
        if (_slicerZoom <= 0)
        {
            var fit = MathF.Min((size.X - 24 * Scale) / image.X, (size.Y - 24 * Scale) / image.Y);
            _slicerZoom = fit >= 1 ? MathF.Floor(fit) : MathF.Max(fit, 0.01f);
            _slicerPan = Vector2.Round((size - image * _slicerZoom) / 2);
        }
        var min = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##slicerCanvas", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        var (hovered, io) = (ImGui.IsItemHovered(), ImGui.GetIO());
        if (hovered && io.MouseWheel != 0)
        {
            var at = (io.MousePos - min - _slicerPan) / _slicerZoom;
            _slicerZoom = Math.Clamp(SceneView2D.Step(_slicerZoom, MathF.Sign(io.MouseWheel)), 1 / 64f, 64);
            _slicerPan = Vector2.Round(io.MousePos - min - at * _slicerZoom);
        }
        var origin = min + _slicerPan;
        var pointer = (io.MousePos - origin) / _slicerZoom;
        var hover = hovered && _slicerDrag is null ? SlicerHit(pointer, atlas) : null;
        if (hover is not null && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (hover.Index >= 0 && !(_slicerSelection.Contains(hover.Index) && !io.KeyCtrl))
            {
                if (!io.KeyCtrl) _slicerSelection.Clear();
                if (!_slicerSelection.Add(hover.Index)) _slicerSelection.Remove(hover.Index);
            }
            else if (hover.Index < 0) _slicerSelection.Clear();
            if (!io.KeyCtrl) _slicerDrag = hover;
        }
        else if (hovered && _slicerDrag is null && (ImGui.IsMouseClicked(ImGuiMouseButton.Middle) || ImGui.IsMouseClicked(ImGuiMouseButton.Right)))
            _slicerDrag = new(SlicerPart.Pan, -1, 0, 0, pointer, _slicerRegions);
        if (_slicerDrag is { } drag) DragSlicer(drag, pointer);

        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(min, min + size, true);
        draw.AddRectFilled(min, min + size, ImGui.GetColorU32(EditorPalette.Color(Palette.Canvas)));
        draw.AddRectFilled(origin, origin + image * _slicerZoom, Color(new(0.3f, 0.32f, 0.36f, 1)));
        draw.AddImage(SlicerImage.Image, origin, origin + image * _slicerZoom);
        draw.AddRect(origin, origin + image * _slicerZoom, Color(new(1, 1, 1, 0.25f)));
        for (var index = 0; index < _slicerRegions.Length; index++)
            if (!_slicerSelection.Contains(index)) DrawSlicerRegion(draw, origin, index, selected: false, atlas);
        foreach (var index in _slicerSelection) DrawSlicerRegion(draw, origin, index, selected: true, atlas);
        draw.PopClipRect();

        var part = _slicerDrag ?? hover;
        if (part is null) return;
        ImGui.SetMouseCursor(part.Part switch
        {
            SlicerPart.Side when part.A != 0 && part.B != 0 => part.A == part.B ? ImGuiMouseCursor.ResizeNWSE : ImGuiMouseCursor.ResizeNESW,
            SlicerPart.Side => part.A != 0 ? ImGuiMouseCursor.ResizeEW : ImGuiMouseCursor.ResizeNS,
            SlicerPart.Border => part.A is 0 or 2 ? ImGuiMouseCursor.ResizeEW : ImGuiMouseCursor.ResizeNS,
            SlicerPart.Pivot or SlicerPart.Pan => ImGuiMouseCursor.ResizeAll,
            _ => ImGuiMouseCursor.Arrow,
        });
    }

    /// <summary>What a press at a pixel takes: the parts of the one selected region first, then a region, then room for a new one.</summary>
    private SlicerDrag? SlicerHit(Vector2 at, bool atlas)
    {
        var reach = 6 * Scale / _slicerZoom;
        if (_slicerSelection is { Count: 1 } && _slicerSelection.First() is var only && _slicerRegions[only].Region is var region)
        {
            var (low, high) = (new Vector2(region.X, region.Y), new Vector2(region.X + region.Width, region.Y + region.Height));
            if (Vector2.Distance(at, PivotOf(region)) <= reach) return Take(SlicerPart.Pivot);
            var near = at.X >= low.X - reach && at.X <= high.X + reach && at.Y >= low.Y - reach && at.Y <= high.Y + reach;
            if (near && !atlas)
            {
                var a = MathF.Abs(at.X - low.X) <= reach ? -1 : MathF.Abs(at.X - high.X) <= reach ? 1 : 0;
                var b = MathF.Abs(at.Y - low.Y) <= reach ? -1 : MathF.Abs(at.Y - high.Y) <= reach ? 1 : 0;
                if (a != 0 || b != 0) return Take(SlicerPart.Side, a, b);
            }
            if (near && region.Borders != Vector4.Zero)
                for (var border = 0; border < 4; border++)
                    if (region.Borders[border] > 0 && MathF.Abs((border is 0 or 2 ? at.X : at.Y) - BorderOf(region, border)) <= reach) return Take(SlicerPart.Border, border);

            SlicerDrag Take(SlicerPart part, int a = 0, int b = 0) => new(part, only, a, b, at, _slicerRegions);
        }
        for (var index = _slicerRegions.Length - 1; index >= 0; index--)
            if (_slicerRegions[index].Region is var each && at.X >= each.X && at.Y >= each.Y && at.X < each.X + each.Width && at.Y < each.Y + each.Height)
                return new(SlicerPart.Body, index, 0, 0, at, _slicerRegions);
        return new(SlicerPart.New, -1, 0, 0, at, _slicerRegions);
    }

    private static Vector2 PivotOf(SpriteRegion region) => new(region.X + region.Pivot.X * region.Width, region.Y + (1 - region.Pivot.Y) * region.Height);

    private static float BorderOf(SpriteRegion region, int border) => border switch
    {
        0 => region.X + region.Borders.X,
        1 => region.Y + region.Borders.Y,
        2 => region.X + region.Width - region.Borders.Z,
        _ => region.Y + region.Height - region.Borders.W,
    };

    private void DragSlicer(SlicerDrag drag, Vector2 at)
    {
        var (width, height) = ((int)SlicerImage.Size.X, (int)SlicerImage.Size.Y);
        if (drag.Part == SlicerPart.Pan)
        {
            _slicerPan += ImGui.GetIO().MouseDelta;
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Middle) && !ImGui.IsMouseDown(ImGuiMouseButton.Right)) _slicerDrag = null;
            return;
        }
        var moved = at - drag.From;
        var away = moved.Length() * _slicerZoom > 3 * Scale;
        var next = drag.Before;
        if (away) next = drag.Part switch
        {
            SlicerPart.Body when !ProjectAssets.IsAtlas(_slicerKey!) => [.. drag.Before.Select((each, index) => _slicerSelection.Contains(index)
                ? each with { Region = SpriteSlicer.Drag(each.Region, 0, 0, Whole(moved), width, height) } : each)],
            SlicerPart.Side => With(region => SpriteSlicer.Drag(region, drag.A, drag.B, Whole(at), width, height)),
            SlicerPart.Pivot => With(region => region with { Pivot = Pivot(region, at) }),
            SlicerPart.Border => With(region => SpriteSlicer.Fit(region with { Borders = Border(region, drag.A, at) }, width, height)),
            SlicerPart.New when !ProjectAssets.IsAtlas(_slicerKey!) && NewRegion() is { } added => [.. drag.Before, new(added, null)],
            _ => next,
        };
        _slicerRegions = next;
        // A new region is gone again while its rectangle is empty.
        _slicerSelection.RemoveWhere(index => index >= next.Length);
        if (drag.Part == SlicerPart.New && next.Length > drag.Before.Length)
        {
            _slicerSelection.Clear();
            _slicerSelection.Add(next.Length - 1);
        }
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, repeat: false))
        {
            _slicerRegions = drag.Before;
            _slicerSelection.RemoveWhere(index => index >= _slicerRegions.Length);
            _slicerDrag = null;
        }
        else if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            _slicerDrag = null;
            if (!next.SequenceEqual(drag.Before)) EditSlicer(next, drag.Before);
            // A click on one of several selected regions leaves only that one.
            else if (!away && drag.Index >= 0 && _slicerSelection.Count > 1)
            {
                _slicerSelection.Clear();
                _slicerSelection.Add(drag.Index);
            }
        }

        SlicerRegion[] With(Func<SpriteRegion, SpriteRegion> change) =>
            [.. drag.Before.Select((each, index) => index == drag.Index ? each with { Region = change(each.Region) } : each)];

        SpriteRegion? NewRegion()
        {
            var edge = new Vector2(width, height);
            var (from, to) = (Vector2.Clamp(Vector2.Min(drag.From, at), Vector2.Zero, edge), Vector2.Clamp(Vector2.Max(drag.From, at), Vector2.Zero, edge));
            var (left, top, right, bottom) = ((int)MathF.Floor(from.X), (int)MathF.Floor(from.Y), (int)MathF.Ceiling(to.X), (int)MathF.Ceiling(to.Y));
            return right <= left || bottom <= top ? null : new(SpriteSlicer.FreeName(drag.Before.Select(each => each.Region), _slicePrefix), left, top, right - left, bottom - top);
        }

        static (int, int) Whole(Vector2 point) => ((int)MathF.Round(point.X), (int)MathF.Round(point.Y));

        // The pivot goes to the edges and the middle of pixels; Ctrl leaves it free.
        static Vector2 Pivot(SpriteRegion region, Vector2 at)
        {
            if (!ImGui.GetIO().KeyCtrl) at = Vector2.Round(at * 2) / 2;
            return new((at.X - region.X) / region.Width, 1 - (at.Y - region.Y) / region.Height);
        }

        static Vector4 Border(SpriteRegion region, int border, Vector2 at)
        {
            var borders = region.Borders;
            var room = border is 0 or 2 ? region.Width - borders[2 - border] : region.Height - borders[4 - border];
            var value = border switch { 0 => at.X - region.X, 1 => at.Y - region.Y, 2 => region.X + region.Width - at.X, _ => region.Y + region.Height - at.Y };
            borders[border] = Math.Clamp(MathF.Round(value), 0, MathF.Max(0, room));
            return borders;
        }
    }

    private void DrawSlicerRegion(ImDrawListPtr draw, Vector2 origin, int index, bool selected, bool atlas)
    {
        var region = _slicerRegions[index].Region;
        var (min, max) = (origin + new Vector2(region.X, region.Y) * _slicerZoom, origin + new Vector2(region.X + region.Width, region.Y + region.Height) * _slicerZoom);
        draw.AddRect(min, max, Color(selected ? Accent : new(0.37f, 0.82f, 1, 0.55f)), 0, ImDrawFlags.None, (selected ? 2 : 1) * Scale);
        if (!selected) return;
        var line = Color(new(0.45f, 0.9f, 0.5f, 0.9f));
        for (var border = 0; border < 4; border++)
        {
            if (region.Borders[border] <= 0) continue;
            var at = BorderOf(region, border) * _slicerZoom;
            if (border is 0 or 2) draw.AddLine(new(origin.X + at, min.Y), new(origin.X + at, max.Y), line, 1.5f * Scale);
            else draw.AddLine(new(min.X, origin.Y + at), new(max.X, origin.Y + at), line, 1.5f * Scale);
        }
        if (_slicerSelection.Count > 1) return;
        if (!atlas)
            foreach (var corner in new[] { min, max, new Vector2(min.X, max.Y), new Vector2(max.X, min.Y) })
                draw.AddRectFilled(corner - new Vector2(3.5f * Scale), corner + new Vector2(3.5f * Scale), Color(Vector4.One));
        var pivot = origin + PivotOf(region) * _slicerZoom;
        draw.AddCircle(pivot, 5 * Scale, Color(new(0.07f, 0.1f, 0.14f, 1)), 0, 3.5f * Scale);
        draw.AddCircle(pivot, 5 * Scale, Color(Accent), 0, 2 * Scale);
    }

    private void DrawSlicerSide(string key, bool atlas)
    {
        if (!atlas) DrawSliceSettings(key);
        if (_slicerSelection.Count > 0) DrawSlicerSelection(atlas);
        EditorWidgets.Section(EditorIcon.Image, "Regions");
        if (_slicerRegions.Length == 0) EditorWidgets.EmptyState("No regions yet. Slice the image, or drag on it to draw one.");
        for (var index = 0; index < _slicerRegions.Length; index++)
        {
            ImGui.PushID(index);
            if (EditorWidgets.SelectionRow($"{_slicerRegions[index].Region.Name}##region", _slicerSelection.Contains(index)))
            {
                var io = ImGui.GetIO();
                if (io.KeyShift && _slicerSelection.Count > 0)
                    for (var each = Math.Min(index, _slicerSelection.Min()); each <= Math.Max(index, _slicerSelection.Min()); each++) _slicerSelection.Add(each);
                else
                {
                    if (!io.KeyCtrl) _slicerSelection.Clear();
                    if (!_slicerSelection.Add(index)) _slicerSelection.Remove(index);
                }
            }
            DragRegionSource(key, index);
            ImGui.PopID();
        }
    }

    /// <summary>One region dragged from the list makes a sprite in the scene, several an animated one. Only saved regions can go.</summary>
    private void DragRegionSource(string key, int index)
    {
        if (SlicerDirty || !ImGui.BeginDragDropSource()) return;
        var indices = _slicerSelection.Contains(index) ? _slicerSelection.Order().ToArray() : [index];
        _draggedAsset = key;
        _draggedImages = [];
        _draggedRegions = [.. indices.Select(each => _slicerRegions[each].Region.Name)];
        ImGui.SetDragDropPayload(AssetPayload, IntPtr.Zero, 0);
        ImGui.TextUnformatted(indices.Length == 1 ? _draggedRegions[0] : $"Animation of {indices.Length} frames");
        ImGui.EndDragDropSource();
    }

    private void DrawSliceSettings(string key)
    {
        EditorWidgets.Section(EditorIcon.LayoutGrid, "Slice");
        EnumCombo("Method", ref _sliceMode);
        if (EditorWidgets.InputText("Name prefix", ref _slicePrefix, 128)) _slicePrefix = _slicePrefix.Trim();
        if (_sliceMode == SliceMode.Grid)
            _sliceGrid = _sliceGrid with
            {
                CellWidth = Whole("Cell width (px)", _sliceGrid.CellWidth, 1), CellHeight = Whole("Cell height (px)", _sliceGrid.CellHeight, 1),
                OffsetX = Whole("Offset X (px)", _sliceGrid.OffsetX), OffsetY = Whole("Offset Y (px)", _sliceGrid.OffsetY),
                SpacingX = Whole("Spacing X (px)", _sliceGrid.SpacingX), SpacingY = Whole("Spacing Y (px)", _sliceGrid.SpacingY),
            };
        else
        {
            _sliceAuto = (Whole("Alpha threshold", _sliceAuto.Threshold, 0, 254), Whole("Smallest size (px)", _sliceAuto.Minimum, 1), Whole("Join closer than (px)", _sliceAuto.Gap));
            ImGui.SetItemTooltip("Parts of one sprite with a gap between them become one region.");
        }
        if (!EditorWidgets.Action("Slice")) return;
        Try(() =>
        {
            var image = SpriteSlicer.Source(_assets, key);
            var regions = _sliceMode == SliceMode.Grid ? SpriteSlicer.Regions(_sliceGrid with { Prefix = _slicePrefix }, image)
                : SpriteSlicer.Automatic(image, _slicePrefix, _sliceAuto.Threshold, _sliceAuto.Minimum, _sliceAuto.Gap);
            if (regions.Length == 0) throw new InvalidOperationException("Nothing to slice: the image is transparent, or the cells do not fit in it.");
            var known = _slicerSaved.Select(each => each.Region.Name).ToHashSet();
            EditSlicer([.. regions.Select(region => new SlicerRegion(region, known.Contains(region.Name) ? region.Name : null))]);
            _slicerSelection.Clear();
        });
    }

    private void DrawSlicerSelection(bool atlas)
    {
        var (width, height) = ((int)SlicerImage.Size.X, (int)SlicerImage.Size.Y);
        var first = _slicerSelection.Min();
        var region = _slicerRegions[first].Region;
        EditorWidgets.Section(EditorIcon.VectorSquare, _slicerSelection.Count == 1 ? region.Name : $"{_slicerSelection.Count} regions");
        if (_slicerSelection.Count == 1 && !atlas)
        {
            var name = region.Name;
            if (CommitText("Name", ref name) && name.Trim() is { Length: > 0 } typed && _slicerRegions.All(each => each.Region.Name != typed))
            {
                EditSlicer([.. _slicerRegions.Select((each, index) => index == first ? each with { Region = each.Region with { Name = typed } } : each)]);
                _slicerField = null;
            }
            var x = region.X;
            Change("X", EditorWidgets.DragInt("X (px)", ref x, 0.2f), each => SpriteSlicer.Fit(each with { X = x }, width, height));
            var y = region.Y;
            Change("Y", EditorWidgets.DragInt("Y (px)", ref y, 0.2f), each => SpriteSlicer.Fit(each with { Y = y }, width, height));
            var wide = region.Width;
            Change("Width", EditorWidgets.DragInt("Width (px)", ref wide, 0.2f), each => SpriteSlicer.Fit(each with { Width = Math.Min(wide, width - each.X) }, width, height));
            var tall = region.Height;
            Change("Height", EditorWidgets.DragInt("Height (px)", ref tall, 0.2f), each => SpriteSlicer.Fit(each with { Height = Math.Min(tall, height - each.Y) }, width, height));
        }
        var pivot = region.Pivot;
        Change("Pivot", EditorWidgets.DragFloat2("Pivot", ref pivot, 0.01f), each => each with { Pivot = SpriteSlicer.Edited(each.Pivot, region.Pivot, pivot) });
        var borders = region.Borders;
        Change("Borders", EditorWidgets.DragFloat4("Borders (px)", ref borders, 0.1f), each => SpriteSlicer.Fit(each with { Borders = Vector4.Max(Vector4.Zero, SpriteSlicer.Edited(each.Borders, region.Borders, borders)) }, width, height));
        ImGui.SetItemTooltip("The left, top, right and bottom edges that a sliced sprite keeps at their size.");
        if (!atlas && EditorWidgets.Action(_slicerSelection.Count == 1 ? "Remove region" : "Remove regions", EditorTone.Danger)) RemoveSlicerRegions();

        // One undo step for a whole drag of a field.
        void Change(string field, bool changed, Func<SpriteRegion, SpriteRegion> edit)
        {
            if (ImGui.IsItemActivated()) _slicerField = null;
            if (!changed) return;
            SlicerRegion[] next = [.. _slicerRegions.Select((each, index) => _slicerSelection.Contains(index) ? each with { Region = edit(each.Region) } : each)];
            if (next.SequenceEqual(_slicerRegions)) return;
            if (_slicerField == field) _slicerRegions = next;
            else EditSlicer(next);
            _slicerField = field;
        }
    }
}
