using System.Numerics;

namespace Vultured;

/// <summary>One layer of a <see cref="DynamicLayerSurface"/>: its settings and the texture scripts draw on.</summary>
public sealed class DynamicLayerState
{
    internal DynamicLayerState(DynamicLayerSurface surface, int index, DynamicLayer settings, DynamicTexture texture)
    {
        Surface = surface;
        Index = index;
        Settings = settings;
        Texture = texture;
    }

    public DynamicLayerSurface Surface { get; }
    /// <summary>Position in the blend order, 0 first.</summary>
    public int Index { get; }
    public DynamicLayer Settings { get; internal set; }
    public string Name => Settings.Name;

    /// <summary>
    /// The layer's RGBA8 texture in the surface's UV set: alpha is the coverage, RGB (sRGB) a tint multiplied with
    /// <see cref="DynamicLayer.Color"/>. Draw on it with any <see cref="DynamicTexture"/> method.
    /// </summary>
    public DynamicTexture Texture { get; internal set; }

    /// <summary>Mean coverage over the texels on the mesh, 0–1, kept up to date by every change of the texture.</summary>
    public float Coverage => Texture.AverageAlpha(Surface.Texels);
}

/// <summary>
/// The runtime half of a Dynamic layers component: a texture per layer over the node's mesh and the
/// <see cref="SurfaceTexels"/> map of that mesh in the layers' UV set. Draw on <see cref="Layers"/> with the
/// <see cref="DynamicTexture"/> API: <see cref="DynamicTexture.PaintSphere(SurfaceTexels, Matrix4x4, Vector3, float, PaintBrush, Vector3?)"/>
/// with <see cref="Texels"/> and <see cref="Node.WorldMatrix"/> for world-space brushes (or <see cref="PaintSphere"/>),
/// <see cref="DynamicTexture.PaintAt"/> for UV brushes. Reach it with <c>App.GetDynamicLayers(node)</c>.
/// The state lives only at runtime; replacing the component's settings or the node's mesh rebuilds it from the settings.
/// </summary>
public sealed class DynamicLayerSurface : IDisposable
{
    private readonly Node _node;
    private readonly List<DynamicLayerState> _layers = [];
    private DynamicLayersSettings? _settings;
    private MeshData? _mesh;
    private long _meshVersion = -1;
    private SurfaceTexels? _texels;
    private bool _disposed;

    internal DynamicLayerSurface(Node node) => _node = node;

#if VULTURED_BROWSER
    /// <summary>The browser player's mesh data for a node's renderer key.</summary>
    internal static Func<Node, MeshData?>? MeshSource { get; set; }
#endif

    public Node Node => _node;
    /// <summary>The settings the surface was last built from.</summary>
    public DynamicLayersSettings Settings => _settings ?? new();
    /// <summary>Side of the layer textures in texels.</summary>
    public int Resolution => Settings.Resolution;
    /// <summary>Which texels of the layer textures lie on the mesh and where, in the mesh's object space.</summary>
    public SurfaceTexels Texels => _texels ?? throw new InvalidOperationException("The surface has no mesh.");
    /// <summary>The UV set the layers follow: chosen by <see cref="DynamicLayersSettings.Uv"/>.</summary>
    public SurfaceUvSource UvSource => Texels.Source;
    /// <summary>The layers, in blend order.</summary>
    public IReadOnlyList<DynamicLayerState> Layers => _layers;
    /// <summary>Bumped when the surface is rebuilt; with the layer textures' versions it changes on every change.</summary>
    internal int Generation { get; private set; }
    /// <summary>Goes up on every change of any layer texture and on every rebuild.</summary>
    public long Version
    {
        get
        {
            long version = Generation;
            foreach (var layer in _layers) version += layer.Texture.Version;
            return version;
        }
    }

    /// <summary>The first layer named <paramref name="name"/>, or null.</summary>
    public DynamicLayerState? Layer(string name)
    {
        foreach (var layer in _layers)
            if (layer.Name == name) return layer;
        return null;
    }

    /// <summary>Bounds of the mesh's surface in world space, from the node's current transform.</summary>
    public Aabb WorldBounds => Texels.Bounds.Transform(_node.WorldMatrix);

    /// <summary>
    /// Stamps <paramref name="brush"/> on layer <paramref name="layer"/> in a sphere given in world space: shorthand for
    /// <c>Layers[layer].Texture.PaintSphere(Texels, Node.WorldMatrix, center, radius, brush, direction)</c>.
    /// </summary>
    /// <returns>The change of the layer's <see cref="DynamicLayerState.Coverage"/>, as a sum of absolute changes.</returns>
    public float PaintSphere(int layer, Vector3 center, float radius, PaintBrush brush, Vector3? direction = null) =>
        _layers[layer].Texture.PaintSphere(Texels, _node.WorldMatrix, center, radius, brush, direction);

    /// <summary>
    /// The nearest point where a world-space <paramref name="ray"/> meets the surface's mesh within
    /// <paramref name="maxDistance"/> (in world units), from the node's current transform. It needs no collider, so a
    /// script can aim a brush on desktop and in the browser alike; back faces count, so glass and thin panels are hit
    /// from either side.
    /// </summary>
    public bool Raycast(Ray ray, float maxDistance, out Vector3 point)
    {
        point = default;
        if (_mesh is null || !Matrix4x4.Invert(_node.WorldMatrix, out var toLocal)) return false;
        var origin = Vector3.Transform(ray.Origin, toLocal);
        var end = Vector3.Transform(ray.Origin + Vector3.Normalize(ray.Direction) * maxDistance, toLocal);
        var length = Vector3.Distance(origin, end);
        if (!(length > 0) || !_mesh.Raycast(new Ray(origin, (end - origin) / length), length, false, out var hit)) return false;
        point = Vector3.Transform(hit.Point, _node.WorldMatrix);
        return true;
    }

    /// <summary>Puts every layer back to the coverage and tint its settings start with.</summary>
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Initialize();
    }

    /// <summary>
    /// Brings the surface in line with the component and the mesh; false when the node has no mesh to lay layers over.
    /// The texel map is rebuilt when the mesh, resolution or UV set changes, the textures when the settings change.
    /// </summary>
    internal bool Refresh()
    {
        if (_disposed || _node.Components?.DynamicLayers is not { } settings) return false;
        if (CurrentMesh() is not { Vertices.Count: > 0 } mesh) return false;
        var version = MeshVersion();
        var rebuildMap = _texels is null || !ReferenceEquals(mesh, _mesh) || version != _meshVersion
            || settings.Resolution != _settings?.Resolution || settings.Uv != _settings?.Uv;
        if (!rebuildMap && SameSettings(settings, _settings)) return true;
        settings.Validate();
        if (rebuildMap)
        {
            _texels = SurfaceTexels.Build(mesh, settings.Uv, settings.Resolution);
            (_mesh, _meshVersion) = (mesh, version);
        }
        var resized = _layers.Count > 0 && _layers[0].Texture.Width != settings.Resolution;
        if (resized)
        {
            foreach (var layer in _layers) layer.Texture.Dispose();
            _layers.Clear();
        }
        while (_layers.Count > settings.Layers.Length)
        {
            _layers[^1].Texture.Dispose();
            _layers.RemoveAt(_layers.Count - 1);
        }
        _settings = settings;
        for (var i = 0; i < settings.Layers.Length; i++)
        {
            if (i < _layers.Count) _layers[i].Settings = settings.Layers[i];
            else
            {
                var size = settings.Resolution;
                var texture = new DynamicTexture(size, size, srgb: true, name: $"Dynamic layer '{settings.Layers[i].Name}' of '{_node.Name}'");
                _layers.Add(new DynamicLayerState(this, i, settings.Layers[i], texture));
            }
        }
        Initialize();
        Generation++;
        return true;
    }

    private static bool SameSettings(DynamicLayersSettings a, DynamicLayersSettings? b) =>
        b is not null && a.Resolution == b.Resolution && a.Uv == b.Uv && a.Layers.AsSpan().SequenceEqual(b.Layers);

    private MeshData? CurrentMesh()
    {
#if VULTURED_BROWSER
        return MeshSource?.Invoke(_node);
#else
        return _node.MeshRenderer?.Mesh?.Source;
#endif
    }

    private long MeshVersion()
    {
#if VULTURED_BROWSER
        return 0;
#else
        return _node.MeshRenderer?.Mesh is { } mesh ? mesh.VertexVersion ^ (mesh.TopologyVersion << 32) : 0;
#endif
    }

    /// <summary>Writes every layer's initial alpha (coverage and pattern) with a white tint, gutters included.</summary>
    private void Initialize()
    {
        var texels = Texels;
        var size = Resolution;
        var pixels = new byte[size * size * 4];
        foreach (var layer in _layers)
        {
            var settings = layer.Settings;
            for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (255, 255, 255, 0);
            var coverage = settings.Coverage;
            var patches = settings.Pattern == LayerPattern.Splotches && coverage is > 0 and < 1
                ? Patches(texels, settings, coverage) : null;
            for (var i = 0; i < texels.Count; i++)
            {
                var value = (byte)MathF.Round((patches?[i] ?? coverage) * 255);
                pixels[texels.Texels[i] * 4 + 3] = value;
                for (var g = texels.GutterStart[i]; g < texels.GutterStart[i + 1]; g++) pixels[texels.Gutter[g] * 4 + 3] = value;
            }
            layer.Texture.SetPixels(new TexelRect(0, 0, size, size), pixels);
        }
    }

    /// <summary>
    /// Patches covering about <paramref name="coverage"/> of the surface: the noise above the level that a share
    /// <paramref name="coverage"/> of the texels exceed, with a soft edge.
    /// </summary>
    private static float[] Patches(SurfaceTexels texels, DynamicLayer settings, float coverage)
    {
        const int bins = 1024;
        const float edge = 0.05f;
        var noise = new float[texels.Count];
        var histogram = new int[bins];
        for (var i = 0; i < noise.Length; i++)
        {
            noise[i] = Splotches(texels.Position(i) * settings.Scale, settings.Seed);
            histogram[Math.Clamp((int)(noise[i] * bins), 0, bins - 1)]++;
        }
        var above = 0;
        var level = 0f;
        for (var bin = bins - 1; bin >= 0; bin--)
        {
            above += histogram[bin];
            if (above < coverage * noise.Length) continue;
            level = (float)bin / bins;
            break;
        }
        for (var i = 0; i < noise.Length; i++)
        {
            var t = Math.Clamp((noise[i] - level + edge) / (2 * edge), 0, 1);
            noise[i] = t * t * (3 - 2 * t);
        }
        return noise;
    }

    /// <summary>Two octaves of hashed value noise, 0–1, continuous in 3D.</summary>
    internal static float Splotches(Vector3 p, int seed) => (Value(p, seed) * 2 + Value(p * 2.03f + new Vector3(17.1f), seed + 1)) / 3;

    private static float Value(Vector3 p, int seed)
    {
        var f = new Vector3(MathF.Floor(p.X), MathF.Floor(p.Y), MathF.Floor(p.Z));
        var t = p - f;
        t = t * t * (new Vector3(3) - 2 * t);
        int x = (int)f.X, y = (int)f.Y, z = (int)f.Z;
        float Corner(int dx, int dy, int dz)
        {
            var h = (uint)(x + dx) * 0x8DA6B343u ^ (uint)(y + dy) * 0xD8163841u ^ (uint)(z + dz) * 0xCB1AB31Fu ^ (uint)seed * 0x9E3779B1u;
            h ^= h >> 13;
            h *= 0x5BD1E995u;
            h ^= h >> 15;
            return (h & 0xFFFFFF) / (float)0xFFFFFF;
        }
        var x00 = float.Lerp(Corner(0, 0, 0), Corner(1, 0, 0), t.X);
        var x10 = float.Lerp(Corner(0, 1, 0), Corner(1, 1, 0), t.X);
        var x01 = float.Lerp(Corner(0, 0, 1), Corner(1, 0, 1), t.X);
        var x11 = float.Lerp(Corner(0, 1, 1), Corner(1, 1, 1), t.X);
        return float.Lerp(float.Lerp(x00, x10, t.Y), float.Lerp(x01, x11, t.Y), t.Z);
    }

    /// <summary>Per-layer values the shaders read: the count, then colour and opacity, then roughness, metallic, tiling and texture use.</summary>
    internal Vector4[] ShaderParameters()
    {
        var values = new Vector4[1 + 2 * DynamicLayersSettings.MaxLayers];
        values[0] = new Vector4(_layers.Count, 0, 0, 0);
        for (var i = 0; i < _layers.Count; i++)
        {
            var layer = _layers[i].Settings;
            values[1 + 2 * i] = new Vector4(layer.Color.X, layer.Color.Y, layer.Color.Z, layer.Opacity);
            values[2 + 2 * i] = new Vector4(layer.Roughness, layer.Metallic, layer.Tiling, layer.Texture is null ? 0 : 1);
        }
        return values;
    }

    /// <summary>Releases the layer textures. The node's runtime does this when the component goes away.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var layer in _layers) layer.Texture.Dispose();
        _layers.Clear();
    }
}
