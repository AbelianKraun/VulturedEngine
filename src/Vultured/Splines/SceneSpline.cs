using System.Numerics;

namespace Vultured.Splines;

/// <summary>
/// The Spline path component of a node at run time: moves, adds and removes its points and samples the curve. Places are in
/// the world; distances run along the curve in the node's own metres. A change shows in the same frame in everything made
/// from the spline: its mesh and collision, the nodes that follow it, and the roads and rivers of
/// <see cref="LandscapeSettings.EditLayers"/>. Get it from <c>App.GetSpline</c>.
/// </summary>
public sealed class SceneSpline
{
    private PathSettings? _curveOf;
    private Spline? _curve;

    internal SceneSpline(Node node) => Node = node;

    public Node Node { get; }

    /// <summary>The component's settings. Setting them changes the component.</summary>
    /// <exception cref="ArgumentException">A value is out of range, or there are too few points.</exception>
    public PathSettings Settings
    {
        get => Node.Components?.Path ?? throw new InvalidOperationException($"'{Node.Name}' has no Spline path component any more.");
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            Node.Components = (Node.Components ?? new()) with { Path = value };
        }
    }

    /// <summary>The curve in the node's space. A change of its points does not reach the component.</summary>
    public Spline Curve
    {
        get
        {
            var settings = Settings;
            if (!ReferenceEquals(settings, _curveOf)) (_curveOf, _curve) = (settings, ScenePaths.Curve(settings));
            return _curve!;
        }
    }

    public int PointCount => Settings.Points.Length;
    public float Length => Curve.Length;

    /// <summary>A control point as the component holds it, in the node's space.</summary>
    public SplinePoint GetPoint(int index) => Settings.Points[index];

    public void SetPoint(int index, SplinePoint point)
    {
        SplinePoint[] points = [.. Settings.Points];
        points[index] = point;
        Settings = Settings with { Points = points };
    }

    /// <summary>The place of a control point in the world.</summary>
    public Vector3 PointPosition(int index) => Vector3.Transform(Settings.Points[index].Position, Node.WorldMatrix);

    /// <summary>Moves a control point to a place in the world. Its roll, scale and handles stay.</summary>
    public void MovePoint(int index, Vector3 position) => SetPoint(index, Settings.Points[index] with { Position = ToNode(position) });

    /// <summary>Adds a control point at the end of the curve.</summary>
    /// <param name="scale">Multiplies the path's width there.</param>
    /// <param name="roll">Radians about the direction of travel.</param>
    public void AddPoint(Vector3 position, float scale = 1, float roll = 0) => InsertPoint(PointCount, position, scale, roll);

    public void InsertPoint(int index, Vector3 position, float scale = 1, float roll = 0)
    {
        List<SplinePoint> points = [.. Settings.Points];
        points.Insert(index, new(ToNode(position), roll, scale));
        Settings = Settings with { Points = [.. points] };
    }

    public void RemovePoint(int index)
    {
        List<SplinePoint> points = [.. Settings.Points];
        points.RemoveAt(index);
        Settings = Settings with { Points = [.. points] };
    }

    public Vector3 PositionAt(float distance) => Vector3.Transform(Curve.GetPositionAtDistance(distance), Node.WorldMatrix);

    /// <summary>Position, direction, up and right side at a distance from the start.</summary>
    public SplineFrame FrameAt(float distance)
    {
        var frame = Curve.GetFrameAtDistance(distance);
        var world = Node.WorldMatrix;
        var tangent = Vector3.Normalize(Vector3.TransformNormal(frame.Tangent, world));
        var right = Vector3.Normalize(Vector3.TransformNormal(frame.Right, world));
        return new(Vector3.Transform(frame.Position, world), tangent, Vector3.Cross(right, tangent), right, frame.Scale);
    }

    /// <summary>The nearest place on the curve to a place in the world.</summary>
    public SplineProjection Project(Vector3 point)
    {
        var nearest = Curve.Project(ToNode(point));
        var place = Vector3.Transform(nearest.Point, Node.WorldMatrix);
        return nearest with { Point = place, Distance = Vector3.Distance(place, point) };
    }

    private Vector3 ToNode(Vector3 position) => Matrix4x4.Invert(Node.WorldMatrix, out var inverse) ? Vector3.Transform(position, inverse)
        : throw new InvalidOperationException($"'{Node.Name}' has no size in some direction, so its spline cannot be edited in the world.");
}

/// <summary>Keeps what is made from the Spline path components of a running scene up to date with them.</summary>
/// <param name="readModule">Reads the first mesh of a model, for deformed modules.</param>
/// <param name="changed">The spline or the size of its node is another.</param>
/// <param name="moved">A node with collision stands elsewhere, or is turned.</param>
/// <param name="removed">The node has no spline any more, or is gone.</param>
internal sealed class SceneSplines(Scene scene, Func<MeshData, Mesh> createMesh, Func<string, MeshData?>? readModule, Action<Node> changed, Action<Node> moved, Action<Node> removed) : IDisposable
{
    private sealed class State(PathSettings settings, Mesh? shown, Matrix4x4 world)
    {
        public PathSettings Settings = settings;
        /// <summary>Where the node was when its collision was made.</summary>
        public Matrix4x4 World = world;
        /// <summary>The mesh the renderer had when it last followed the spline. A script that shows another one keeps it.</summary>
        public Mesh? Shown = shown;
        /// <summary>The mesh made here.</summary>
        public Mesh? Own;
        /// <summary>The last search that found the node.</summary>
        public int Visit;
    }

    private readonly Dictionary<Node, State> _states = [];
    private long _edits = -1;
    private int _visit;

    /// <summary>The host calls it after the scripts and before what uses the splines. It costs next to nothing while no node changes.</summary>
    public void Update()
    {
        // Moving a node is no edit, so the few that have collision are looked at.
        foreach (var (node, state) in _states)
            if (state.Settings.Collision && node.WorldMatrix is var world && world != state.World && node.Components?.Path is not null)
            {
                var same = Matrix4x4.Decompose(world, out var scale, out _, out _) && Matrix4x4.Decompose(state.World, out var before, out _, out _) && Vector3.Distance(scale, before) < 1e-4f;
                state.World = world;
                (same ? moved : changed)(node);
            }
        if (_edits == Node.Edits) return;
        _visit++;
        Follow(scene.Root);
        foreach (var (node, state) in _states)
        {
            if (state.Visit == _visit) continue;
            Drop(node, state);
            _states.Remove(node);
            removed(node);
        }
        _edits = Node.Edits;
    }

    // Runs in every frame in which a script changes any component, so it makes no garbage.
    private void Follow(Node node)
    {
        if (node.Components?.Path is { } path)
        {
            if (!_states.TryGetValue(node, out var state))
            {
                Show(node);
                state = _states[node];
            }
            else if (!ReferenceEquals(state.Settings, path))
            {
                var before = state.Settings;
                (state.Settings, state.World) = (path, node.WorldMatrix);
                Build(node, state, before);
                changed(node);
            }
            state.Visit = _visit;
        }
        var children = node.Children;
        for (var i = 0; i < children.Count; i++)
            if (!children[i].Transient) Follow(children[i]);
    }

    /// <summary>Gives the spline of a node its mesh, unless it shows one already. Its collision needs it before the next <see cref="Update"/>.</summary>
    public void Show(Node node)
    {
        if (node.Components?.Path is not { } path || _states.ContainsKey(node)) return;
        var state = _states[node] = new(path, node.MeshRenderer?.Mesh, node.WorldMatrix);
        if (state.Shown is null) Build(node, state, path);
    }

    /// <summary>Takes the mesh that a tool made from the changed settings, and follows the spline from there.</summary>
    public void Adopt(Node node)
    {
        if (!_states.TryGetValue(node, out var state) || node.Components?.Path is not { } path || node.MeshRenderer?.Mesh is not { } mesh || ReferenceEquals(mesh, state.Shown)) return;
        Drop(node, state);
        _states[node] = new(path, mesh, node.WorldMatrix) { Visit = state.Visit };
    }

    /// <summary>Lets go of the mesh made here, which must not be drawn once it is gone.</summary>
    private static void Drop(Node node, State state)
    {
        if (state.Own is not { } own) return;
        if (node.MeshRenderer is { } renderer && ReferenceEquals(renderer.Mesh, own)) renderer.Mesh = null;
        own.Dispose();
        state.Own = null;
    }

    private void Build(Node node, State state, PathSettings before)
    {
        if (node.MeshRenderer is not { } renderer || !ReferenceEquals(renderer.Mesh, state.Shown)) return;
        MeshData? data;
        try
        {
            data = PathMesh.Build(state.Settings, readModule);
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException)
        {
            Log.Write(LogLevel.Warning, $"The spline of '{node.Name}' cannot make its mesh: {error.Message}", new(LogTopic.Game, node));
            return;
        }
        if (data is null)
        {
            // A rail without a mesh of its own can be on a node with a model.
            if (before.Geometry != PathGeometry.None) renderer.Mesh = state.Shown = null;
        }
        else if (state.Own is { } own)
        {
            own.SetGeometry(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(data.Vertices), System.Runtime.InteropServices.CollectionsMarshal.AsSpan(data.Indices));
            renderer.Mesh = state.Shown = own;
        }
        else renderer.Mesh = state.Shown = state.Own = createMesh(data);
    }

    public void Dispose()
    {
        foreach (var (node, state) in _states) Drop(node, state);
        _states.Clear();
    }
}
