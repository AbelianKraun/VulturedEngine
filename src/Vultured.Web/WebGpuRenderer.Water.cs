using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using Vultured.Player;

namespace Vultured.Web;

// Water components on WebGPU, as Renderer.Water.cs and WaterRenderer.cs draw them on desktop: each surface keeps its
// ripple grids on the GPU, and rain drops rings where nothing shelters the water. WetShore soaks the ground around it
// through the decals (WebGpuRenderer.Decals.cs).
internal sealed partial class WebGpuRenderer
{
    private sealed record WaterSurface(int Water, int Mesh, int Version, int IndexCount, bool Owned);

    private readonly Dictionary<WaterBody, WaterSurface> _water = [];
    private readonly HashSet<WaterBody> _sceneWater = [];
    private readonly List<WaterBody> _staleWater = [];
    private static readonly uint[] OceanIndexCounts = new uint[OceanGrid.Levels];
    private static int _oceanMesh;
    private static Texture? _waterAlong, _waterRipples;
    private static bool _wavesUploaded;
    private static bool _warnedRealistic, _warnedFluid;
    private static readonly List<WaterBody> Waters = [];
    private static UnderwaterView _underwater;

    // The FFT ocean needs compute passes the web player does not have, so it draws neither that sea nor the view in it.
    private static bool IsDrawn(WaterBody body) => !(body.HasOceanWaves && body.Current.Preset == WaterPreset.Realistic);

    /// <summary>Finds the water the camera is in and packs the waters that throw light patterns, for the frame's uniforms.</summary>
    private static GpuUnderwater PrepareUnderwater(IEnumerable<Scene> scenes, Camera camera, float aspect)
    {
        Waters.Clear();
        foreach (var scene in scenes) Collect(scene.Root);
        _underwater = UnderwaterView.Of(Waters, camera, aspect);
        return _underwater.Pack(Waters, camera.Position);

        static void Collect(Node node)
        {
            if (!node.Visible) return;
            if (node.Components?.Water is not null && node.Runtime.Water is { } body && body.Refresh() && IsDrawn(body)) Waters.Add(body);
            foreach (var child in node.Children) Collect(child);
        }
    }

    /// <summary>
    /// Draws the Water component of every visible node in <paramref name="scene"/>, follows edits to the settings and
    /// node transforms, and drops this frame's rain from <paramref name="rain"/> where <paramref name="sheltered"/> allows.
    /// </summary>
    internal void DrawWater(Scene scene, Camera camera, float delta, WeatherSystem? weather, Func<Vector3, bool> sheltered)
    {
        _sceneWater.Clear();
        Collect(scene.Root);
        _staleWater.Clear();
        foreach (var body in _water.Keys)
            if (!_sceneWater.Contains(body)) _staleWater.Add(body);
        foreach (var body in _staleWater) ReleaseWater(body);

        var (oceanCenter, level) = WaterSurfaceUniforms.OceanPlacement(camera.Position, camera.Far);
        foreach (var body in _sceneWater)
        {
            if (weather is not null) body.Rain(delta, WeatherRendering.RainOn(body, weather), sheltered);
            if (!IsDrawn(body))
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
            var draw = WaterSurfaceUniforms.For(body, open, open ? oceanCenter : default, _underwater);
            DrawWaterSurface(surface.Water, surface.Mesh, open ? (int)OceanIndexCounts[level] : surface.IndexCount, Bytes(draw),
                body.FlowMap is { } flow ? TextureId(assets, flow) : body.Current is { FlowsAlong: true, FlowMap: null } ? TextureId(assets, _waterAlong ??= new(GraphicsDevice.Browser, 1, 1, WaterFlow.AlongTexel, srgb: false)) : WaterTexture(body.Current.FlowMap),
                body.NormalMap is { } normal ? TextureId(assets, normal) : body.Current is { FlowsAlong: true, NormalMap: null } ? TextureId(assets, _waterRipples ??= new(GraphicsDevice.Browser, WaterFlow.RippleSide, WaterFlow.RippleSide, WaterFlow.RipplePixels(), srgb: false)) : WaterTexture(body.Current.NormalMap), [.. impulses], steps,
                body.Ripples.CourantSquared, RippleGrid.Damping);
        }

        void Collect(Node node)
        {
            if (!node.Visible) return;
            if (node.Components?.Water is not null && node.Runtime.Water is { } body && body.Refresh()) _sceneWater.Add(body);
            // The web player neither steps nor draws liquid, so a Fluid component stays an empty node there.
            if (node.Components?.Fluid is not null && !_warnedFluid)
            {
                Log.Warning("Liquid (the Fluid component) is not simulated or drawn on the web: see docs/WEB.md.");
                _warnedFluid = true;
            }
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
            if (node.MeshRenderer?.Mesh is { IsDisposed: false } mesh && Hits(mesh, node.WorldMatrix)) return true;
        }
        return false;

        bool Hits(Mesh mesh, Matrix4x4 world)
        {
            if (!ray.Intersects(mesh.LocalBox.Transform(world), out var entry) || entry > Reach) return false;
            // The direction is not renormalised in local space, so distances stay in world units.
            return Matrix4x4.Invert(world, out var inverse) && mesh.Geometry.Raycast(ray.Transform(inverse), Reach, cullBackFaces: false, out _);
        }
    }

    /// <summary>Submits the frame, then frees what no pass draws any more.</summary>
    internal static void EndFrame()
    {
        SubmitGraphs();
        Submit();
        DeliverFrame();
        ReleaseUnusedTextures();
        ReleaseDisposedMeshes();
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
}
