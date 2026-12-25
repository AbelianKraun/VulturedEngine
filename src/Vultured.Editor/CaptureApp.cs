using System.Numerics;
using System.Text.Json;

namespace Vultured.Editor;

/// <summary>Plays a scene to a frame, stops it there and takes a picture of each view.</summary>
internal sealed class CaptureApp : PlayerApp
{
    /// <summary>Frames a view is drawn before its picture, for what builds up over several, such as exposure.</summary>
    private const int SettleFrames = 16;
    private const int MostLabels = 60;
    /// <summary>How far down a name moves to find room beside the others, before it is left out.</summary>
    private const int NameRows = 4;

    private readonly CaptureSpec _spec;
    private readonly string[] _views;
    private readonly CaptureLabel[][] _labels;
    private readonly bool _prefab;
    private Node[] _nodes = [];
    private Camera? _camera;
    /// <summary>The view being drawn, or -1 while the scene plays.</summary>
    private int _view = -1;
    private int _frames;

    public static async Task<int> RunSpec(Workspace workspace, string file)
    {
        var spec = JsonSerializer.Deserialize<CaptureSpec>(await File.ReadAllTextAsync(file), Workspace.Json)!;
        var artifact = await new ScriptSources(workspace).Compile(CancellationToken.None);
        using var app = new CaptureApp(workspace, spec, artifact.Assembly);
        return app.Run();
    }

    public CaptureApp(Workspace workspace, CaptureSpec spec, byte[]? assembly) : this(workspace, spec, assembly, workspace.Settings, new ProjectAssets(workspace.Assets)) { }

    private CaptureApp(Workspace workspace, CaptureSpec spec, byte[]? assembly, ProjectSettings settings, ProjectAssets assets) : base(assets, spec.Scene,
        ProjectAssets.IsPrefab(spec.Scene) ? [.. workspace.ListScenes(), spec.Scene] : workspace.ListScenes(), name => Read(workspace, assets, name), assembly,
        new ApplicationOptions
        {
            Title = settings.Name, Width = (settings.Window ?? new()).Width, Height = (settings.Window ?? new()).Height, Samples = (settings.Window ?? new()).Samples,
            Deterministic = true, Visible = false, VSync = false, Validation = spec.Validation, DebugView = spec.DebugView, InputScript = "",
        },
        EditorTools.SaveStorage(settings), layers: settings.Layers, additive: spec.Additive, input: settings.Input, actions: workspace.ReadInputMap(settings),
        audio: settings.Audio, playerOptions: settings.StartOptions(), quality: settings.Quality?.Tiers, localization: workspace.ReadLocalization(settings, spec.Language))
    {
        _spec = spec;
        _views = spec.Options.Views();
        _labels = new CaptureLabel[_views.Length][];
        _prefab = ProjectAssets.IsPrefab(spec.Scene);
    }

    /// <summary>A prefab is shown as it was made: with a light, and without its scripts, which expect a scene.</summary>
    private static Scene Read(Workspace workspace, ProjectAssets assets, string name)
    {
        var scene = PlayableScene.Load(workspace, assets, name);
        if (!ProjectAssets.IsPrefab(name)) return scene;
        foreach (var node in SceneEditing.Traverse(scene.Root)) node.Behaviours.Clear();
        if (scene.SunNode is null) scene.CreateSun(EditorApp.PreviewLightDirection, DirectionalLightSettings.Daylight, "Preview light");
        return scene;
    }

    private bool Playing => _view < 0;
    private IEnumerable<Scene> Scenes => AdditiveScenes.Prepend(Scene);

    protected override Camera RenderCamera => _camera ?? base.RenderCamera;
    internal override ReadOnlySpan<View> RenderViews => _camera is null ? base.RenderViews : [];
    internal override float? SimulationDelta => Playing ? base.SimulationDelta : null;

    protected override void OnBeforeUpdate()
    {
        if (Playing)
        {
            base.OnBeforeUpdate();
            if (Time.FrameCount < (_prefab ? 0 : _spec.Frames)) return;
            _nodes = CaptureView.Resolve(Scenes.Select(scene => scene.Root), _spec.Options.Nodes ?? []);
            if (_spec.Options.Isolate)
            {
                foreach (var scene in Scenes) CaptureView.Isolate(scene, _nodes);
                Renderer.Terrain = null;
            }
            Show(0);
        }
        else if (++_frames == SettleFrames - 1) Renderer.RequestScreenshot(_spec.Picture(_view));
        else if (_frames == SettleFrames)
        {
            if (_view + 1 < _views.Length) Show(_view + 1);
            else
            {
                File.WriteAllText(Path.Combine(_spec.Folder, CaptureSpec.LabelFile), JsonSerializer.Serialize(_labels, Workspace.Json));
                Window.Close();
            }
        }
    }

    protected override void OnUpdate()
    {
        if (Playing) base.OnUpdate();
    }

    private void Show(int view)
    {
        (_view, _frames) = (view, 0);
        Scene.ExposureMeter.Reset();
        var options = _spec.Options;
        var main = Scene.MainCamera;
        switch (_views[view])
        {
            case "main":
                _camera = null;
                break;
            case "camera":
                _camera = SceneCamera(CaptureView.Resolve(Scenes.Select(scene => scene.Root), [options.Camera!]));
                break;
            case "position":
                _camera = new Camera { Position = options.Position!.Value, FieldOfView = main.FieldOfView, Near = MathF.Min(main.Near, 0.1f), Far = MathF.Max(main.Far, 1000), IgnoresParallax = true };
                _camera.LookAt(options.Target ?? Subject().Center);
                break;
            case var angle:
                _camera = CaptureView.Frame(angle, Subject(), Canvas.Size.X / Canvas.Size.Y, main.FieldOfView);
                break;
        }
    }

    /// <summary>What the angles frame: the chosen nodes, or all that the scene draws.</summary>
    private Aabb Subject()
    {
        var bounds = _nodes.Length > 0 ? EditorApp.WorldBounds(_nodes) : CaptureView.Overview(Scenes.SelectMany(scene => scene.Root.Children));
        return bounds.IsEmpty ? new(new(-1), new(1)) : bounds;
    }

    private Camera SceneCamera(Node[] nodes)
    {
        foreach (var node in nodes)
        {
            if (node.Runtime.Camera is { } camera) return camera;
            if (node.Runtime.VirtualCamera is not { } shot) continue;
            var pose = shot.Preview(Canvas.Size.X / Canvas.Size.Y) ?? shot.Pose;
            return new Camera
            {
                Position = pose.Position, Projection = pose.Projection, FieldOfView = pose.FieldOfView, OrthographicSize = pose.OrthographicSize, Near = pose.Near, Far = pose.Far,
                ViewBasis = (pose.Forward, Vector3.Transform(Vector3.UnitY, pose.Rotation)),
            };
        }
        throw new ArgumentException($"The node '{_spec.Options.Camera}' has no Camera or Virtual camera component.");
    }

    protected override void OnDrawOverlay()
    {
        if (Playing) return;
        _labels[_view] = _spec.Options.Labels ? DrawLabels() : [];
        if (_spec.Options.ContactSheet) DrawCaption(_views[_view]);
    }

    /// <summary>The largest objects, each with its box and its name where that covers no other name.</summary>
    private CaptureLabel[] DrawLabels()
    {
        const float line = 1.5f, padding = 3;
        var text = _spec.Options.ContactSheet && _views.Length > 1 ? 24f : 14f;
        var size = Canvas.Size;
        var roots = _nodes.Length > 0 ? _nodes : Scenes.SelectMany(scene => scene.Root.Children);
        var labels = CaptureView.Labelled(roots)
            .Select(node => (Node: node, Box: CaptureView.Project(RenderCamera, CaptureView.Bounds(node, RenderCamera), size)))
            .Where(item => item.Box is not null).Select(item => (item.Node, item.Box!.Value.Min, Size: item.Box.Value.Max - item.Box.Value.Min))
            .OrderByDescending(item => item.Size.X * item.Size.Y).Take(MostLabels).ToArray();
        var taken = new List<(Vector2 Min, Vector2 Max)>();
        foreach (var (node, min, box) in labels)
        {
            var hue = (node.Id.GetHashCode() & 0xff) / 256f * MathF.Tau;
            var color = new Vector4(0.65f + 0.35f * MathF.Cos(hue), 0.65f + 0.35f * MathF.Cos(hue + 2.1f), 0.65f + 0.35f * MathF.Cos(hue + 4.2f), 1);
            Canvas.DrawRect(min, box with { Y = line }, color);
            Canvas.DrawRect(min with { Y = min.Y + box.Y - line }, box with { Y = line }, color);
            Canvas.DrawRect(min, box with { X = line }, color);
            Canvas.DrawRect(min with { X = min.X + box.X - line }, box with { X = line }, color);

            var name = Canvas.MeasureText(node.Name, text) + new Vector2(2 * padding);
            var at = Vector2.Max(Vector2.Zero, Vector2.Min(min, size - name));
            for (var row = 1; row < NameRows && Taken(at, name); row++) at.Y = MathF.Min(at.Y + name.Y, size.Y - name.Y);
            if (Taken(at, name)) continue;
            taken.Add((at, at + name));
            Canvas.DrawRect(at, name, new(0.05f, 0.06f, 0.08f, 0.85f));
            Canvas.DrawText(node.Name, at + new Vector2(padding), text, color);
        }
        // The canvas has units of its own, which a project can scale; the picture has pixels.
        var pixels = Canvas.Scale;
        return [.. labels.Select(item => new CaptureLabel(item.Node.Id, item.Node.Name, item.Min.X * pixels, item.Min.Y * pixels, item.Size.X * pixels, item.Size.Y * pixels))];

        bool Taken(Vector2 at, Vector2 name) => taken.Exists(other =>
            at.X < other.Max.X && at.X + name.X > other.Min.X && at.Y < other.Max.Y && at.Y + name.Y > other.Min.Y);
    }

    /// <summary>Large enough to read once the contact sheet made the picture smaller.</summary>
    private void DrawCaption(string caption)
    {
        var text = 16f * CaptureView.Columns(_views.Length);
        var size = Canvas.MeasureText(caption, text) + new Vector2(text);
        var at = new Vector2(0, Canvas.Size.Y - size.Y);
        Canvas.DrawRect(at, size, new(0.05f, 0.06f, 0.08f, 0.85f));
        Canvas.DrawText(caption, at + new Vector2(text / 2), text, Vector4.One);
    }
}
