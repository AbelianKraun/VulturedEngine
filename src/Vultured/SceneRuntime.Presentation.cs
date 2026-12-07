namespace Vultured;

public sealed partial class SceneRuntime
{
    private readonly Dictionary<Node, View> _cameraViews = [];
    private readonly List<WorldText> _authoredTexts = [];
    private readonly Dictionary<Node, Material?> _monitorMaterials = [];
    private View? _implicitCameraView;
    private static readonly Lazy<WorldTextFont> DefaultWorldFont = new(() => WorldTextFont.FromFile(SystemFonts.FindDefault()));

    internal static WorldText CreateWorldText(Node node, WorldTextSettings settings) => settings.Create(node, DefaultWorldFont.Value);

    private void AddPresentation(Node node)
    {
        if (node.Components?.WorldText is { } text)
        {
            var instance = CreateWorldText(node, text);
            _authoredTexts.Add(instance);
            _scene.WorldTexts.Add(instance);
        }
        // The main camera is the scene's own view; the other cameras each draw into a view of their own.
        if (node.Components?.Camera is { Main: false } camera)
        {
            var view = camera.CreateView();
            view.Owner = node;
            if (camera.OutputWidth > 0)
                view.Target = _services.CreateViewTexture(camera.OutputWidth, camera.OutputHeight, node.Name);
            _cameraViews.Add(node, view);
            CameraSettings.Follow(view.Camera, node);
            _scene.Views.Add(view);
        }
    }

    private void AddMainViewForOffscreenCameras()
    {
        if (_cameraViews.Count == 0 || _scene.Views.Any(view => view.Target is null)) return;
        _implicitCameraView = new View(_scene.MainCamera) { Order = int.MaxValue };
        _scene.Views.Add(_implicitCameraView);
    }

    private void BindMonitor(Node node, Node[] nodes)
    {
        if (node.Components?.Camera?.MonitorNode is not { } target || _cameraViews[node].Target is not { } texture) return;
        var id = Guid.Parse(target);
        var monitor = nodes.FirstOrDefault(candidate => candidate.Id == id && candidate.MeshRenderer?.Mesh is not null)
            ?? throw new ArgumentException($"Camera '{node.Name}' needs a monitor node with a mesh.");
        if (!_monitorMaterials.TryAdd(monitor, monitor.MeshRenderer!.Material))
            throw new ArgumentException($"Monitor '{monitor.Name}' already displays another camera.");
        monitor.MeshRenderer.Material = _services.CreateViewMaterial(texture);
    }

    private void UpdateCameras()
    {
        foreach (var (node, view) in _cameraViews)
            CameraSettings.Follow(view.Camera, node);
    }
}
