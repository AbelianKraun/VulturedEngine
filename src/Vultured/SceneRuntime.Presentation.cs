namespace Vultured;

public sealed partial class SceneRuntime
{
    private readonly Dictionary<Node, View> _cameraViews = [];
    private readonly List<(Node Node, WorldText Text)> _authoredTexts = [];
    private readonly Dictionary<Node, (Node Camera, Material? Original, Material View)> _monitorMaterials = [];
    private View? _implicitCameraView;
    private static readonly Lazy<WorldTextFont> DefaultWorldFont = new(() => WorldTextFont.FromFile(SystemFonts.FindDefault()));

    internal static WorldText CreateWorldText(Node node, WorldTextSettings settings) => settings.Create(node, DefaultWorldFont.Value);

    private void AddPresentation(Node node)
    {
        if (node.Components?.WorldText is { } text)
        {
            var instance = ShownText(node, text);
            _authoredTexts.Add((node, instance));
            _scene.WorldTexts.Add(instance);
        }
        // The main camera is the scene's own view; the other cameras each draw into a view of their own.
        if (node.Components?.Camera is { Main: false } camera) AddCamera(node, camera);
    }

    private void AddCamera(Node node, CameraSettings camera)
    {
        var view = camera.CreateView();
        view.Owner = node;
        if (camera.OutputWidth > 0)
            view.Target = OwnBy(node, _services.Renderer.CreateViewTexture(camera.OutputWidth, camera.OutputHeight, node.Name));
        _cameraViews.Add(node, view);
        CameraSettings.Follow(view.Camera, node);
        _scene.Views.Add(view);
    }

    /// <summary>The text in the language of the game, in no scene yet.</summary>
    private WorldText ShownText(Node node, WorldTextSettings settings)
    {
        var text = CreateWorldText(node, settings);
        if (settings.TextKey is { } key) text.Text = _services.Localization.Text(key);
        return text;
    }

    private void AddMainViewForOffscreenCameras()
    {
        if (_implicitCameraView is not null || _cameraViews.Count == 0 || _scene.Views.Any(view => view.Target is null)) return;
        _implicitCameraView = new View(_scene.MainCamera) { Order = int.MaxValue };
        _scene.Views.Add(_implicitCameraView);
    }

    private void BindMonitor(Node node)
    {
        if (node.Components?.Camera?.MonitorNode is not { } target || _cameraViews[node].Target is not { } texture) return;
        var id = Guid.Parse(target);
        var monitor = Scene.AuthoredNodes(_scene.Root).FirstOrDefault(candidate => candidate.Id == id && candidate.MeshRenderer?.Mesh is not null)
            ?? throw new ArgumentException($"Camera '{node.Name}' needs a monitor node with a mesh.");
        if (_monitorMaterials.ContainsKey(monitor))
            throw new ArgumentException($"Monitor '{monitor.Name}' already displays another camera.");
        var material = OwnBy(node, _services.Renderer.CreateViewMaterial(texture));
        _monitorMaterials.Add(monitor, (node, monitor.MeshRenderer!.Material, material));
        monitor.MeshRenderer.Material = material;
    }

    private void RemovePresentation(HashSet<Node> nodes)
    {
        _authoredTexts.RemoveAll(item => nodes.Contains(item.Node) && _scene.WorldTexts.Remove(item.Text));
        RemoveCameras(nodes);
    }

    private void RemoveCameras(HashSet<Node> nodes)
    {
        foreach (var (monitor, (camera, original, view)) in _monitorMaterials.ToArray())
        {
            if (!nodes.Contains(monitor) && !nodes.Contains(camera)) continue;
            _monitorMaterials.Remove(monitor);
            if (monitor.MeshRenderer is { } shown) shown.Material = original;
            if (!nodes.Contains(camera)) continue;
            // Copies of the monitor share the picture that ends with its camera.
            foreach (var node in Scene.AuthoredNodes(_scene.Root))
                if (node.MeshRenderer is { } renderer && renderer.Material == view) renderer.Material = original;
        }
        foreach (var node in nodes)
            if (_cameraViews.Remove(node, out var view)) _scene.Views.Remove(view);
        if (_cameraViews.Count > 0 || _implicitCameraView is null) return;
        _scene.Views.Remove(_implicitCameraView);
        _implicitCameraView = null;
    }

    private void UpdateCameras()
    {
        foreach (var (node, view) in _cameraViews)
            CameraSettings.Follow(view.Camera, node);
    }
}
