using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>An arrow in points of a canvas. A loop leaves a box and comes back to it at <see cref="Start"/>.</summary>
internal readonly record struct NodeArrow(Vector2 Start, Vector2 End, bool Loop = false);

/// <summary>How a box of a <see cref="NodeCanvas"/> looks.</summary>
internal readonly record struct NodeBox(Vector2 Position, string Title)
{
    public string? Detail { get; init; }
    public bool Selected { get; init; }
    public bool Hovered { get; init; }
    /// <summary>The color of the frame, for what a running game says about the box.</summary>
    public Vector4? Edge { get; init; }
    /// <summary>A bar at its left side: where things begin.</summary>
    public bool Marked { get; init; }
    /// <summary>A second frame behind it: there are boxes inside.</summary>
    public bool Stacked { get; init; }
    public bool Round { get; init; }
    /// <summary>A bar along its lower side, from 0 to 1.</summary>
    public float? Progress { get; init; }
    /// <summary>Where arrows are drawn from, from the middle of the box.</summary>
    public Vector2? Port { get; init; }
}

/// <summary>
/// The boxes and arrows shared by the Animator, the Logic graph and the Dialogue window: the view that pans and zooms, what the pointer
/// is over, and the drawing. Places are in points of the canvas, which the zoom and the scale of the editor turn into pixels.
/// </summary>
internal sealed class NodeCanvas
{
    public static readonly Vector2 BoxSize = new(156, 40);
    /// <summary>Where a state has the dot its transitions are drawn from.</summary>
    public static readonly Vector2 RightPort = new(BoxSize.X / 2, 0);
    /// <summary>How near the pointer must be to an arrow, in points.</summary>
    private const float ArrowReach = 7;

    private Vector2 _pan, _origin, _size;
    private float _zoom = 1;
    private bool _panning;
    private EditorPalette _palette;

    /// <summary>Shows every box at the next frame.</summary>
    public bool FrameNext { get; set; } = true;
    /// <summary>The pointer in points of the canvas.</summary>
    public Vector2 Pointer { get; private set; }
    public bool Hovered { get; private set; }
    /// <summary>Whether a button pressed on the canvas is still down.</summary>
    public bool Held { get; private set; }

    /// <summary>The pixels of a point.</summary>
    public float Unit => _zoom * EditorStyle.Scale;
    /// <summary>The height of the text of a box.</summary>
    public float FontSize => ImGui.GetFontSize() * _zoom;
    /// <summary>The size of the view in points.</summary>
    public Vector2 View => _size / Unit;
    /// <summary>What a place is moved by to count from the upper left corner of the view.</summary>
    public Vector2 Scroll { get => _pan + View / 2; set => _pan = value - View / 2; }

    /// <summary>Takes the rest of the window and reads the pointer.</summary>
    public void Begin(EditorPalette palette, IEnumerable<Vector2> boxes)
    {
        _palette = palette;
        _origin = ImGui.GetCursorScreenPos();
        _size = Vector2.Max(ImGui.GetContentRegionAvail(), new(40 * EditorStyle.Scale));
        if (FrameNext) Show([.. boxes]);
        ImGui.InvisibleButton("##canvas", _size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        (Hovered, Held) = (ImGui.IsItemHovered(), ImGui.IsItemActive());
        var io = ImGui.GetIO();
        var middle = _origin + _size / 2;
        Pointer = (io.MousePos - middle) / Unit - _pan;
        if (!Hovered || io.MouseWheel == 0) return;
        _zoom = Math.Clamp(_zoom * MathF.Pow(1.15f, io.MouseWheel), .3f, 2);
        // The point under the pointer stays there.
        _pan = (io.MousePos - middle) / Unit - Pointer;
    }

    public void StartPan() => _panning = true;

    public void Pan()
    {
        if (!_panning) return;
        if (Held) _pan += ImGui.GetIO().MouseDelta / Unit;
        else _panning = false;
    }

    /// <summary>How far the pointer has gone from a place on the screen, or null while it may still be a click.</summary>
    public Vector2? DraggedFrom(Vector2 pressed) =>
        ImGui.GetIO().MousePos - pressed is var way && way.Length() > 3 * EditorStyle.Scale ? way / Unit : null;

    private void Show(Vector2[] places)
    {
        FrameNext = false;
        if (places.Length == 0)
        {
            (_zoom, _pan) = (1, default);
            return;
        }
        var margin = BoxSize / 2 + new Vector2(18);
        var (low, high) = (places.Aggregate(Vector2.Min) - margin, places.Aggregate(Vector2.Max) + margin);
        var fit = _size / EditorStyle.Scale / (high - low);
        _zoom = Math.Clamp(MathF.Min(fit.X, fit.Y), .3f, 1.1f);
        _pan = -(low + high) / 2;
    }

    public static bool Within(Vector2 box, Vector2 pointer) =>
        Vector2.Abs(pointer - box) is var gap && gap.X <= BoxSize.X / 2 + 6 && gap.Y <= BoxSize.Y / 2;

    public static bool OnPort(Vector2 box, Vector2 port, Vector2 pointer) => Vector2.Distance(pointer, box + port) < 9;

    /// <summary>The arrow from one box to another, or back to the same one. <paramref name="count"/> numbers the arrows of the same way from 1.</summary>
    public static NodeArrow Between(Vector2 start, Vector2 end, bool same, int count)
    {
        if (same || start == end) return new(end + new Vector2(BoxSize.X / 2 - 24 * count, -BoxSize.Y / 2), default, true);
        // Arrows the other way and further ones between the same boxes run beside each other.
        var along = Vector2.Normalize(end - start);
        var beside = new Vector2(-along.Y, along.X) * (7 + 13 * (count - 1));
        return new(Edge(start, along) + beside, Edge(end, -along) + beside);

        static Vector2 Edge(Vector2 middle, Vector2 way)
        {
            var reach = BoxSize / 2 / Vector2.Max(Vector2.Abs(way), new(1e-4f));
            return middle + way * MathF.Min(reach.X, reach.Y);
        }
    }

    public int? ArrowAt(IReadOnlyList<NodeArrow> arrows)
    {
        var (nearest, reach) = ((int?)null, ArrowReach);
        for (var number = 0; number < arrows.Count; number++)
        {
            var (start, end, loop) = arrows[number];
            float distance;
            if (loop) distance = MathF.Abs(Vector2.Distance(Pointer, start) - 10);
            else
            {
                var line = end - start;
                var share = line.LengthSquared() > 0 ? Math.Clamp(Vector2.Dot(Pointer - start, line) / line.LengthSquared(), 0, 1) : 0;
                distance = Vector2.Distance(Pointer, start + line * share);
            }
            if (distance < reach) (nearest, reach) = (number, distance);
        }
        return nearest;
    }

    private static uint Paint(uint rgb) => ImGui.GetColorU32(EditorPalette.Color(rgb));

    /// <summary>Draws the ground. What follows is cut off at the edge until the clip rectangle is popped.</summary>
    public ImDrawListPtr BeginDraw()
    {
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(_origin, _origin + _size, true);
        draw.AddRectFilled(_origin, _origin + _size, Paint(_palette.Canvas), 5 * EditorStyle.Scale);
        var step = 40 * Unit;
        var color = ImGui.GetColorU32(EditorPalette.Color(_palette.Border) with { W = .35f });
        var first = OnScreen(Vector2.Zero) - _origin;
        for (var x = first.X % step; x < _size.X; x += step) draw.AddLine(_origin + new Vector2(x, 0), _origin + new Vector2(x, _size.Y), color);
        for (var y = first.Y % step; y < _size.Y; y += step) draw.AddLine(_origin + new Vector2(0, y), _origin + new Vector2(_size.X, y), color);
        return draw;
    }

    public Vector2 OnScreen(Vector2 point) => _origin + _size / 2 + (point + _pan) * Unit;

    public void DrawArrow(ImDrawListPtr draw, NodeArrow arrow, uint color, float width, float? progress = null)
    {
        var unit = Unit;
        var start = OnScreen(arrow.Start);
        if (arrow.Loop)
        {
            draw.AddCircle(start, 10 * unit, color, 0, width * EditorStyle.Scale);
            Head(start - new Vector2(0, 10 * unit), Vector2.UnitX);
            if (progress is { } turned) draw.AddCircleFilled(start + 10 * unit * new Vector2(MathF.Sin(turned * MathF.Tau), -MathF.Cos(turned * MathF.Tau)), 5 * unit, color);
            return;
        }
        var end = OnScreen(arrow.End);
        draw.AddLine(start, end, color, width * EditorStyle.Scale);
        if ((end - start).LengthSquared() < 1) return;
        Head((start + end) / 2, Vector2.Normalize(end - start));
        if (progress is { } share) draw.AddCircleFilled(Vector2.Lerp(start, end, share), 6 * unit, color);

        void Head(Vector2 at, Vector2 way)
        {
            var side = new Vector2(-way.Y, way.X) * 5 * unit;
            draw.AddTriangleFilled(at + way * 7 * unit, at - way * 5 * unit + side, at - way * 5 * unit - side, color);
        }
    }

    public void DrawBox(ImDrawListPtr draw, in NodeBox box)
    {
        var unit = Unit;
        var (low, high) = (OnScreen(box.Position - BoxSize / 2), OnScreen(box.Position + BoxSize / 2));
        var rounding = (box.Round ? BoxSize.Y / 2 : 6) * unit;
        if (box.Stacked) draw.AddRect(low + new Vector2(4, -4) * unit, high + new Vector2(4, -4) * unit, Paint(_palette.InputBorder), rounding, ImDrawFlags.None, 1.5f * EditorStyle.Scale);
        draw.AddRectFilled(low, high, Paint(box.Selected ? _palette.Selected : box.Hovered ? _palette.Hover : _palette.Card), rounding);
        if (box.Progress is { } share)
            draw.AddRectFilled(new(low.X + 6 * unit, high.Y - 7 * unit), new(low.X + 6 * unit + (high.X - low.X - 12 * unit) * share, high.Y - 4 * unit), ImGui.GetColorU32(EditorPalette.Green), 2 * unit);
        var edge = box.Edge is { } color ? ImGui.GetColorU32(color) : box.Selected ? ImGui.GetColorU32(EditorPalette.Color(_palette.Accent)) : Paint(_palette.InputBorder);
        draw.AddRect(low, high, edge, rounding, ImDrawFlags.None, (box.Edge is not null || box.Selected ? 2 : 1) * EditorStyle.Scale);
        if (box.Marked) draw.AddRectFilled(low + new Vector2(0, 8 * unit), new(low.X + 4 * unit, high.Y - 8 * unit), ImGui.GetColorU32(EditorPalette.Color(_palette.Accent)), 2 * unit);

        var font = ImGui.GetFont();
        var (large, small) = (ImGui.GetFontSize() * _zoom, ImGui.GetFontSize() * _zoom * .8f);
        draw.PushClipRect(low, high, true);
        Text(box.Title, large, box.Detail is null ? 0 : -7, Paint(_palette.Text));
        if (box.Detail is not null) Text(box.Detail, small, 8, ImGui.GetColorU32(EditorPalette.Muted));
        draw.PopClipRect();
        if (box.Port is { } port) draw.AddCircleFilled(OnScreen(box.Position + port), (box.Hovered ? 5 : 3) * unit, ImGui.GetColorU32(box.Hovered ? EditorPalette.Color(_palette.Accent) : EditorPalette.Muted));

        void Text(string text, float height, float down, uint color)
        {
            var width = ImGui.CalcTextSize(text).X * height / ImGui.GetFontSize();
            var at = new Vector2(MathF.Max(low.X + 9 * unit, (low.X + high.X - width) / 2), (low.Y + high.Y - height) / 2 + down * unit);
            draw.AddText(font, height, at, color, text);
        }
    }
}
