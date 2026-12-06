using Vultured.Physics.Soft;

namespace Vultured;

public sealed partial class SceneRuntime
{
    private readonly Dictionary<Node, (SoftObject Body, SoftMesh Mesh, Node Display, Mesh? Original)> _deformables = [];
    private readonly Dictionary<Node, (WaterBody Body, Mesh? Original)> _rivers = [];
    private readonly List<(Node Node, RippleSettings Settings, Node Target)> _ripples = [];
    private readonly Dictionary<Node, double> _nextRipple = [];
    private SoftWorld? _soft;
    private bool _softLinked;

    private SoftWorld GetSoftWorld()
    {
        if (_soft is not null) return _soft;
        _softLinked = _physics is not null;
        return _soft = new SoftWorld(_physics, new SoftWorldOptions { GroundHeight = _softLinked ? null : 0 });
    }

    private void AddSimulation(Node node, SceneRuntimeResources assets)
    {
        if (node.Components is { } components &&
            (components.Cloth is not null && components.SoftBody is not null ||
             components.River is not null && (components.Cloth is not null || components.SoftBody is not null)))
            throw new ArgumentException($"Node '{node.Name}' can have one river, cloth or soft body surface.");
        if (node.Components?.River is { } settings)
        {
            var river = settings.Create(node, node.Mesh?.Source, Linear(settings.FlowMap), Linear(settings.NormalMap));
            _services.AddWater(river);
            _rivers.Add(node, (river, node.Mesh));
            node.Mesh = null;
        }
        if (node.Components?.Cloth is { } cloth) AddDeformable(node, cloth.Create(node), cloth.Color);
        else if (node.Components?.SoftBody is { } softBody) AddDeformable(node, softBody.Create(node), softBody.Color);

        Texture? Linear(string? key) => key is null ? null : assets.ResolveLinearTexture?.Invoke(key) ??
            _services.Own(_services.Assets.AcquireTexture(assets.AssetPath(key), srgb: false)).Asset;
    }

    private void AddDeformable(Node node, SoftObject body, System.Numerics.Vector4 color)
    {
        if (_rivers.ContainsKey(node) || _deformables.ContainsKey(node))
            throw new InvalidOperationException($"Node '{node.Name}' already has a simulated surface.");
        var material = node.Material ?? _services.CreateMaterial(color);
        var mesh = new SoftMesh(_application.Device, body);
        try
        {
            GetSoftWorld().Add(body);
            var display = node.Add(new Node("Deformed surface")
            {
                Transient = true, MeshInWorldSpace = true, Mesh = mesh.Mesh, Material = material,
                LayerMask = node.LayerMask, RayMask = node.RayMask,
            });
            _deformables.Add(node, (body, mesh, display, node.Mesh));
            node.Mesh = null;
        }
        catch
        {
            _soft?.Remove(body);
            mesh.Dispose();
            throw;
        }
    }

    private bool RemoveDeformable(Node node)
    {
        if (!_deformables.Remove(node, out var item)) return false;
        _soft?.Remove(item.Body);
        node.Remove(item.Display);
        node.Mesh ??= item.Original;
        item.Mesh.Dispose();
        return true;
    }

    private void AddRipple(Node node, RippleSettings settings)
    {
        settings.Validate();
        var target = settings.RiverNode is null ? node :
            Guid.TryParse(settings.RiverNode, out var id) ? _rivers.Keys.FirstOrDefault(river => river.Id == id) : null;
        if (target is null || !_rivers.ContainsKey(target))
            throw new ArgumentException($"Ripple on '{node.Name}' needs a river node.");
        _ripples.Add((node, settings, target));
    }

    private void UpdateSimulation(Time time)
    {
        if (_soft is not null)
        {
            if (!_softLinked) _soft.Advance(time.Delta);
            foreach (var (node, (body, mesh, display, _)) in _deformables)
            {
                display.Visible = body.World == _soft;
                display.LayerMask = node.LayerMask;
                if (display.Visible) mesh.Update(_soft.Alpha);
            }
        }
        foreach (var (node, settings, target) in _ripples)
        {
            var river = _rivers[target].Body;
            if (river.Owner is null || !Visible(node) || time.Total < _nextRipple.GetValueOrDefault(node)) continue;
            settings.Emit(node, river);
            _nextRipple[node] = time.Total + settings.Interval;
        }
    }

    private void DisposeSimulation()
    {
        _services.ClearWater();
        foreach (var node in _deformables.Keys.ToArray()) RemoveDeformable(node);
        foreach (var (node, (_, mesh)) in _rivers) node.Mesh = mesh;
        _soft?.Dispose();
    }
}
