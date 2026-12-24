using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private WaterRenderer? _water;
    private double? _lastWaterFrame;
    private readonly HashSet<WaterBody> _sceneWater = [];
    private readonly List<WaterBody> _staleWater = [];

    /// <summary>
    /// Draws the Water component of every visible node in <paramref name="scenes"/>, following edits to the settings and
    /// the node transforms, and stops drawing the ones that are gone. With <paramref name="delta"/> it also drops this
    /// frame's rain on them from the first scene's weather.
    /// </summary>
    internal void ApplySceneWater(IReadOnlyList<Scene> scenes, float? delta)
    {
        _sceneWater.Clear();
        foreach (var scene in scenes) CollectWater(scene.Root);
        foreach (var body in _sceneWater)
        {
            if (!ReferenceEquals(body.Owner, this)) AddWater(body);
            else _water!.Refresh(body, _flatNormalMap);
        }
        _staleWater.Clear();
        if (_water is not null)
            foreach (var body in _water.Bodies)
                if (!_sceneWater.Contains(body)) _staleWater.Add(body);
        foreach (var body in _staleWater) RemoveWater(body);

        if (delta is { } seconds && scenes.Count > 0 && scenes[0].Weather is { } weather)
        {
            var scene = scenes[0];
            foreach (var body in _sceneWater) body.Rain(seconds, WeatherRendering.RainOn(body, weather), point => Sheltered(scene, point));
        }

        void CollectWater(Node node)
        {
            if (!node.Visible) return;
            if (node.Components?.Water is not null && node.Runtime.Water is { } body && body.Refresh())
            {
                if (Resolver(node) is { } resolve) body.ResolveTextures(resolve);
                _sceneWater.Add(body);
            }
            foreach (var child in node.Children) CollectWater(child);
        }

        Func<string, Texture?>? Resolver(Node node)
        {
            while (node.Parent is { } parent) node = parent;
            foreach (var scene in scenes)
                if (scene.Root == node) return scene.ResolveLinearSceneTexture;
            return null;
        }
    }

    // Rain reaches a point on the water unless a drawn mesh other than water lies above it.
    private static bool Sheltered(Scene scene, Vector3 point) =>
        SceneQueries.RaycastWith(scene.Root, ShelterGeometry, new Ray(point + Vector3.UnitY * 0.05f, Vector3.UnitY),
            out _, 200, RaycastPrecision.Triangles, cullBackFaces: false);

    private static readonly Func<Node, SceneQueries.RayGeometry?> ShelterGeometry = static node =>
        node.Components?.Water is null && node.MeshRenderer?.Mesh is { } mesh
            ? new SceneQueries.RayGeometry(mesh.Bounds, mesh.LocalBox, mesh.Source) : null;

    private void AddWater(WaterBody body)
    {
        if (body.Owner is not null) throw new InvalidOperationException("The water body belongs to another renderer.");
        if (!_gd.GraphicsQueueSupportsCompute)
            throw new NotSupportedException("Water requires compute support on the graphics/present queue.");
        _water ??= new WaterRenderer(_gd, _frameLayout, OpaqueInputs.Layout, _samples, _debug);
        _water.Add(body, _flatNormalMap);
        body.Owner = this;
    }

    private void RemoveWater(WaterBody body)
    {
        if (_water is not { } water || !water.Remove(body)) return;
        if (!water.Active)
        {
            _water = null;
            _gd.DeferDestroy(water.Dispose);
            ReleaseUnusedOpaqueInputs();
        }
    }

    private void RecordWaterSimulation(CommandBuffer cmd)
    {
        if (_water is not { Active: true } water)
        {
            _lastWaterFrame = null;
            return;
        }

        var now = Now;
        var delta = FrameDeltaSeconds ?? (float)(now - (_lastWaterFrame ?? now));
        _lastWaterFrame = now;
        delta = float.IsFinite(delta) ? MathF.Max(0, delta) : 0;
        water.RecordSimulation(cmd, delta);
        water.RecordOceanSimulation(cmd, delta, _profiler);
    }
}
