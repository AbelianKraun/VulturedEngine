using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using Vultured.Player;

namespace Vultured.Web;

// Water components on WebGPU, as Renderer.Water.cs and WaterRenderer.cs draw them on desktop: each surface keeps its
// ripple grids on the GPU, rain drops rings where nothing shelters the water, and WetShore soaks the ground around it.
internal sealed partial class WebGpuRenderer
{
    /// <summary>The most wet-shore masks a frame applies; webgpu.js sizes its uniform for this many.</summary>
    internal const int MaxWetShores = 32;

    private sealed record WaterSurface(int Water, int Mesh, int Version, int IndexCount, bool Owned);

    [StructLayout(LayoutKind.Sequential)]
    private record struct WaterDraw(WaterSurfaceUniforms Surface, Vector4 Screen);

    private readonly Dictionary<WaterBody, WaterSurface> _water = [];
    private readonly HashSet<WaterBody> _sceneWater = [];
    private readonly List<WaterBody> _staleWater = [];
    private static readonly List<WetMask> WetShores = [];
    private static readonly uint[] OceanIndexCounts = new uint[OceanGrid.Levels];
    private static int _oceanMesh;
    private static bool _wavesUploaded;
    private static bool _warnedRealistic;

    /// <summary>
    /// Draws the Water component of every visible node in <paramref name="scene"/>, follows edits to the settings and
    /// node transforms, and drops this frame's rain from <paramref name="rain"/> where <paramref name="sheltered"/> allows.
    /// </summary>
    internal void DrawWater(Scene scene, Camera camera, float delta, float rain, Func<Vector3, bool> sheltered)
    {
        _sceneWater.Clear();
        Collect(scene.Root);
        _staleWater.Clear();
        foreach (var body in _water.Keys)
            if (!_sceneWater.Contains(body)) _staleWater.Add(body);
        foreach (var body in _staleWater) ReleaseWater(body);

        var (oceanCenter, level) = WaterSurfaceUniforms.OceanPlacement(camera.Position, camera.Far);
        var screenSpace = scene.Rendering.ScreenSpace;
        var screen = new Vector4(screenSpace.Reflections ? 1 : 0, screenSpace.ReflectionDistance, screenSpace.ReflectionThickness, 0);
        foreach (var body in _sceneWater)
        {
            if (rain > 0) body.Rain(delta, rain, sheltered);
            if (body.HasOceanWaves && body.Current.Preset == WaterPreset.Realistic)
            {
                if (!_warnedRealistic) Log.Warning("The realistic ocean is not drawn on the web: see docs/WEB.md.");
                _warnedRealistic = true;
                continue;
            }
            if (!_water.TryGetValue(body, out var surface) || surface.Version != body.SurfaceVersion)
            {
                if (surface is not null) ReleaseWater(body);
                _water[body] = surface = CreateWater(body);
            }

            // The ripple grids step on the GPU only: the CPU mirror would cost the interpreter too much per frame.
            var steps = body.AdvanceClock(delta);
            var impulses = new List<float>();
            if (steps > 0)
            {
                foreach (var impulse in body.PendingImpulses)
                    impulses.AddRange([impulse.GridPosition.X, impulse.GridPosition.Y, impulse.GridRadius, impulse.Velocity]);
                body.HasRipples |= body.PendingImpulses.Count > 0;
                body.PendingImpulses.Clear();
            }
            if (!body.HasRipples) steps = 0;

            var open = body.Surface is null;
            var draw = new WaterDraw(WaterSurfaceUniforms.For(body, open, open ? oceanCenter : default), screen);
            DrawWaterSurface(surface.Water, surface.Mesh, open ? (int)OceanIndexCounts[level] : surface.IndexCount, Bytes(draw),
                WaterTexture(body.Current.FlowMap), WaterTexture(body.Current.NormalMap), [.. impulses], steps,
                body.Ripples.CourantSquared, RippleGrid.Damping);

            if (WetShores.Count < MaxWetShores && body.WetShoreDecal() is { } wet && WetMask.From(wet.Transform, wet.Settings) is { } mask
                && mask.Visible(ViewFrustum, camera.Position)) WetShores.Add(mask);
        }

        void Collect(Node node)
        {
            if (!node.Visible) return;
            if (node.Components?.Water is not null && node.Runtime.Water is { } body && body.Refresh()) _sceneWater.Add(body);
            foreach (var child in node.Children) Collect(child);
        }
    }

    private WaterSurface CreateWater(WaterBody body)
    {
        if (!_wavesUploaded)
        {
            // The analytic ocean's wave tables, as WaterRenderer uploads them.
            WaterWaves(MemoryMarshal.AsBytes<Vector4>([.. WaterBody.GerstnerWaves, .. ToonWaves.Waves]).ToArray());
            _wavesUploaded = true;
        }
        if (body.Surface is { } geometry) return new(AddWater(), Upload(geometry), body.SurfaceVersion, geometry.Indices.Count, Owned: true);
        if (_oceanMesh == 0) _oceanMesh = Upload(OceanGrid.Create(OceanIndexCounts));
        return new(AddWater(), _oceanMesh, body.SurfaceVersion, 0, Owned: false);
    }

    private void ReleaseWater(WaterBody body)
    {
        if (!_water.Remove(body, out var surface)) return;
        RemoveWater(surface.Water);
        if (surface.Owned) ReleaseMesh(surface.Mesh);
    }

    // A flow or normal map from the settings, or 0 for the flat default (still flow, flat normal).
    private int WaterTexture(string? key)
    {
        if (key is null) return 0;
        try
        {
            return LoadTexture(key, BuildAssetKind.Linear);
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            Log.Warning($"Water cannot load '{key}': {error.Message}");
            return _textures[(key, BuildAssetKind.Linear)] = 0;
        }
    }

    /// <summary>Rain reaches a point on the water unless a drawn mesh other than water lies above it, as on desktop.</summary>
    internal bool Sheltered(Scene scene, Vector3 point)
    {
        const float Reach = 200;
        var ray = new Ray(point + Vector3.UnitY * 0.05f, Vector3.UnitY);
        foreach (var node in WebSceneRendering.VisibleNodes(scene.Root))
        {
            if (node.Components?.Water is not null) continue;
            var world = node.WorldMatrix;
            if (node.Components?.MeshRenderer is { Mesh: { } key } && Hits(ResolvePart(key), world)) return true;
            if (node.Components?.Model?.Asset is not { } asset || GetAnimator(node) is not { } pose) continue;
            var model = Model(asset);
            for (var index = 0; index < model.Nodes.Count; index++)
            {
                if (model.Nodes[index].Mesh < 0) continue;
                var primitives = model.Meshes[model.Nodes[index].Mesh].Primitives;
                for (var primitive = 0; primitive < primitives.Count; primitive++)
                {
                    var id = $"model:{asset}#{index}/{primitive}";
                    if (!_meshes.TryGetValue(id, out var part)) _meshes[id] = part = ModelPart(model, primitives[primitive]);
                    if (Hits(part, pose.World(index) * world)) return true;
                }
            }
        }
        return false;

        bool Hits(Part part, Matrix4x4 world)
        {
            if (!ray.Intersects(part.Bounds.Transform(world), out var entry) || entry > Reach) return false;
            // The direction is not renormalised in local space, so distances stay in world units.
            return Matrix4x4.Invert(world, out var inverse) && part.Data.Raycast(ray.Transform(inverse), Reach, cullBackFaces: false, out _);
        }
    }

    /// <summary>Hands the frame's wet-shore masks to the mesh shader and submits the frame.</summary>
    internal static void EndFrame()
    {
        var masks = new WetMask[MaxWetShores];
        WetShores.CopyTo(masks);
        WetShoreMasks(WetShores.Count, MemoryMarshal.AsBytes(masks.AsSpan()).ToArray());
        WetShores.Clear();
        Submit();
    }

    [JSImport("addWater", "vulturedWeb")]
    private static partial int AddWater();
    [JSImport("removeWater", "vulturedWeb")]
    private static partial void RemoveWater(int water);
    [JSImport("drawWater", "vulturedWeb")]
    private static partial void DrawWaterSurface(int water, int mesh, int indexCount, byte[] uniforms, int flow, int normal,
        float[] impulses, int steps, float courantSquared, float damping);
    [JSImport("waterWaves", "vulturedWeb")]
    private static partial void WaterWaves(byte[] waves);
    [JSImport("wetShores", "vulturedWeb")]
    private static partial void WetShoreMasks(int count, byte[] masks);
}
