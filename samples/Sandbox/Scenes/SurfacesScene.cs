using System.Diagnostics;
using System.Numerics;
using Vultured;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.Vulkan;
using StbImageSharp;

/// <summary>
/// Surface detail in one yard. Masonry bays on the left compare parallax occlusion, hardware tessellation and plain
/// normal mapping; a concrete quay on the right carries projected decals and Behaviour-spawned impacts; a billboard
/// behind shows one texture as RGBA8, BC1 and BC7. T switches to a flat, evenly lit view of the billboard. P flies to the
/// Dynamic layers bay behind the camera, where a script washes, soaps and repaints meshes, L to a row of one model
/// drawn with simpler levels of detail the further it is, and G to a hall of textures that stream.
/// </summary>
internal sealed partial class SurfacesScene : DemoScene
{
    private static readonly Vector3 DisplacementOrigin = new(-5.2f, 0.27f, 0);
    private static readonly Vector3 DecalsOrigin = new(5.4f, 0, 0.3f);
    private static readonly Vector3 PanelsOrigin = new(0, 5, -6.5f);
    private static readonly Vector3 SunColor = new(3.2f, 2.85f, 2.5f);

    private static readonly string[] Samples = ["rgba8.ktx2", "bc1.ktx2", "bc7.ktx2"];
    private static readonly Format[] Formats = [Format.R8G8B8A8Srgb, Format.BC1RgbSrgbBlock, Format.BC7SrgbBlock];
    private static readonly string[] Labels = ["RGBA8 / source", "BC1 / 4 bpp", "BC7 / 8 bpp"];
    private readonly CompressionPanel[] _panels = new CompressionPanel[3];
    private readonly double[] _psnr = new double[3];
    private readonly double[] _cookMs = new double[3];
    private readonly Ktx2UploadStats[] _uploads = new Ktx2UploadStats[3];
    private int _size;

    private SceneRuntime _runtime = null!;
    private DisplacementDemo _displacement = null!;
    private (Lighting Lighting, float Bloom, float LensFlare, float GodRays)? _beforeComparison;

    public override string Name => "surfaces";
    public override string Description =>
        "Parallax occlusion and tessellation, projected decals with scripted impacts, RGBA8, BC1 and BC7 textures side by side, dynamic layers washed and repainted by a script, a detailed model at seven distances with its levels of detail, and a hall of large textures that stream within a small memory budget.";
    public override bool FreeCamera => _beforeComparison is null;

    protected override void OnLoad()
    {
        PlaceOverviewCamera();
        Scene.Rendering.ScreenSpace.AmbientOcclusion = true;
        Scene.Rendering.ScreenSpace.Reflections = true;
        Scene.Rendering.PostProcessing.MotionBlur = true;
        AddGround(new(0.24f, 0.26f, 0.27f, 1), checkered: false);
        // The grime layer of the Dynamic layers panel tiles the shared checker.
        _runtime = Own(new SceneRuntime(App, Scene, assets: new()
        {
            OpenTextureAsset = CookTextures(), ResolveTexture = key => key == "Assets/checker.png" ? Shared.Checker : null,
        }));

        var bays = Scene.Root.Add(new Node("Displacement bays"));
        bays.Transform.Position = DisplacementOrigin;
        _displacement = _runtime.App.AddBehaviour<DisplacementDemo>(bays);
        AddDecals();
        AddPanels();
        AddLayersBay();
        AddLodRow();
    }

    private void PlaceOverviewCamera()
    {
        Scene.MainCamera.Projection = ProjectionMode.Perspective;
        PlaceCamera(new(0, 5.2f, 9.8f), new(0, 1.9f, -3));
    }

    /// <summary>Cooks the source image to RGBA8, BC1 and BC7, measuring each, and returns the opener for the cooked files.</summary>
    private Func<string, bool, bool, Stream> CookTextures()
    {
        _size = Options.TextureBenchmark ? 2048 : 512;
        var source = CreateImage(_size);
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (int i = 0; i < Samples.Length; i++)
        {
            using var stream = new MemoryStream();
            long start = Stopwatch.GetTimestamp();
            CookedTexture.Write(stream, source, Formats[i], streaming: new(TextureStreamingMode.Resident));
            _cookMs[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            assets[Samples[i]] = stream.ToArray();

            stream.Position = 0;
            var decoded = CookedTexture.Read(stream);
            _psnr[i] = Psnr(source.Data, decoded.Data);
            using var heatmap = new MemoryStream();
            CookedTexture.Write(heatmap, ErrorHeatmap(source, decoded), Format.R8G8B8A8Srgb);
            assets[Heatmap(Samples[i])] = heatmap.ToArray();
        }
        return (key, _, _) => new MemoryStream(_hallFiles.GetValueOrDefault(key) ?? assets[key], writable: false);
    }

    private void AddPanels()
    {
        var quad = Own(Mesh.Create(Device, MeshData.Plane(2.45f)));
        var stand = Paint(new(0.05f, 0.06f, 0.07f, 1), metallic: 0.4f, roughness: 0.5f);
        for (int i = 0; i < Samples.Length; i++)
        {
            var x = (i - 1) * 2.72f;
            Add("Panel stand", Shared.Cube, stand, new(x, (PanelsOrigin.Y - 1.2f) / 2, PanelsOrigin.Z - 0.08f),
                new(0.12f, PanelsOrigin.Y - 1.2f, 0.12f));
            var node = Scene.Root.Add(new Node(Samples[i], quad, null));
            node.Transform.Position = PanelsOrigin + new Vector3(x, 0.05f, 0);
            node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
            _panels[i] = _runtime.App.AddBehaviour<CompressionPanel>(node);
            _uploads[i] = Device.TextureUploads;
            var texture = node.MeshRenderer!.Material!.Albedo;
            Log.Info(FormattableString.Invariant(
                $"Texture comparison {_size}x{_size} {Labels[i]}: {texture.PixelFormat}, {texture.MipLevels} mips, {texture.GpuBytes} GPU bytes, cook {_cookMs[i]:F2} ms, load {_uploads[i].LastLoadMilliseconds:F2} ms, GPU {_uploads[i].LastGpuMilliseconds:F3} ms, PSNR {_psnr[i]:F2} dB"));
        }
    }

    /// <summary>
    /// The flat view: an orthographic camera square on the billboard, a dim sky, a head-on sun and no shadows, bloom,
    /// lens flare or god rays, so the three panels differ only by their compression. The sun stops moving meanwhile.
    /// </summary>
    private void SetComparisonView(bool on)
    {
        if (on == (_beforeComparison is not null)) return;
        if (on)
        {
            SetLayersView(false);
            SetLodsView(false);
            SetHallView(false);
        }
        var rendering = Scene.Rendering;
        if (on)
        {
            _beforeComparison = (Scene.Lighting, rendering.BloomStrength, rendering.LensFlareStrength, rendering.GodRayStrength);
            Scene.Lighting = new Lighting(new Vector3(0.028f, 0.043f, 0.075f), new Vector3(0.055f, 0.072f, 0.095f),
                new Vector3(0.03f, 0.04f, 0.065f)) { CloudCoverage = 0, ShadowDistance = 0 };
            rendering.BloomStrength = rendering.LensFlareStrength = rendering.GodRayStrength = 0;
            SetSun(new Vector3(0, -0.3f, -1), new Vector3(2.8f));
            Scene.MainCamera.Projection = ProjectionMode.Orthographic;
            Scene.MainCamera.OrthographicSize = 2.45f;
            PlaceCamera(PanelsOrigin + new Vector3(0, 0, 3), PanelsOrigin);
        }
        else
        {
            var before = _beforeComparison!.Value;
            Scene.Lighting = before.Lighting;
            (rendering.BloomStrength, rendering.LensFlareStrength, rendering.GodRayStrength) = (before.Bloom, before.LensFlare, before.GodRays);
            SetSun(color: SunColor);
            PlaceOverviewCamera();
            _beforeComparison = null;
        }
        _displacement.AnimateSun = !on;
    }

    public override void Update(float deltaSeconds)
    {
        var pointer = TryPointerRay(out var ray) ? ray : (Ray?)null;
        _impacts.PointerRay = _layersView || _lodsView || _hallView ? null : pointer;
        _layers.PointerRay = _layersView ? pointer : null;
        _runtime.Update(Time);
        if (_layersView)
        {
            DrawHint(_layers.Hint);
            return;
        }
        if (_lodsView)
        {
            DrawLods();
            return;
        }
        if (_hallView)
        {
            DrawHall();
            return;
        }
        // The yard view sees the billboard from afar, so its labels shrink there.
        var flat = _beforeComparison is not null;
        for (var i = 0; i < 3; i++)
            DrawWorldLabel(_displacement.Label(i), DisplacementOrigin + new Vector3(DisplacementDemo.BayX(i), 2.45f, -1.6f), 13);
        for (int i = 0; i < Labels.Length; i++)
        {
            var x = (i - 1) * 2.72f;
            DrawWorldLabel(Labels[i], PanelsOrigin + new Vector3(x, 1.65f, 0), flat ? 22 : 14);
            string details = i == 0 ? "Reference" : FormattableString.Invariant($"{_psnr[i]:F1} dB PSNR");
            DrawWorldLabel(details, PanelsOrigin + new Vector3(x, -1.42f, 0), flat ? 17 : 13);
        }
        var error = _panels[0].ShowError ? "Textures (error: blue low, yellow high)" : "Error map";
        DrawHint(FormattableString.Invariant(
            $"T {(flat ? "Yard view" : "Texture view")}   P Dynamic layers   L Levels of detail   G Texture hall   H {error}   1 Compare  2 None  3 POM  4 Tess  -/+ Height ({_displacement.Height:F2} m)   F/Click Impact   C Clear"));
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.P) SetLayersView(!_layersView);
        if (key == Key.L) SetLodsView(!_lodsView);
        if (key == Key.G) SetHallView(!_hallView);
        if (_layersView || _lodsView || _hallView) return;
        switch (key)
        {
            case Key.T: SetComparisonView(_beforeComparison is null); break;
            case Key.Number1: _displacement.Select(null); break;
            case Key.Number2: _displacement.Select(DisplacementMode.None); break;
            case Key.Number3: _displacement.Select(DisplacementMode.Parallax); break;
            case Key.Number4: _displacement.Select(DisplacementMode.Tessellation); break;
            case Key.Minus: _displacement.ChangeHeight(-0.02f); break;
            case Key.Equal: _displacement.ChangeHeight(0.02f); break;
        }
    }

    public override void DrawStats()
    {
        if (!ImGui.CollapsingHeader("Texture comparison")) return;
        ImGui.Text($"{_size} x {_size}, full mip chain");
        for (int i = 0; i < Labels.Length; i++)
        {
            var texture = _panels[i].Source;
            ImGui.Text($"{Labels[i]}: {texture.GpuBytes / 1048576d:F2} MiB ({texture.PixelFormat})");
            ImGui.Text($"Cook {_cookMs[i]:F2} ms | Load {_uploads[i].LastLoadMilliseconds:F2} ms | GPU {_uploads[i].LastGpuMilliseconds:F3} ms");
        }
    }

    protected override void OnUnload() => Renderer.ResetScreenSpaceHistory();

    internal static string Heatmap(string key) => $"error-{key}";

    private static ImageResult CreateImage(int size)
    {
        var rgba = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float u = (x + 0.5f) / size, v = (y + 0.5f) / size;
            float dx = u - 0.50f, dy = v - 0.48f;
            float r = MathF.Sqrt(dx * dx + dy * dy);
            float angle = MathF.Atan2(dy, dx);
            var color = Vector3.Lerp(new(14, 21, 53), new(66, 116, 159), v);
            if (r < 0.32f)
            {
                float bands = 0.5f + 0.5f * MathF.Sin(118 * dy + 3 * MathF.Sin(9 * dx) + 1.5f * MathF.Cos(28 * r));
                color = Vector3.Lerp(new(24, 164, 184), new(242, 98, 91), bands);
                float z = MathF.Sqrt(1 - r * r / (0.32f * 0.32f));
                color *= 0.44f + 0.56f * Math.Clamp(z - dx + dy, 0f, 1f);
                if (MathF.Abs(MathF.Sin(38 * angle + 92 * r)) < 0.075f)
                    color += new Vector3(25, 30, 20);
            }
            else if (r is > 0.355f and < 0.415f && MathF.Sin(11 * angle) > -0.25f)
                color = Vector3.Lerp(new(252, 173, 86), new(221, 88, 174), u);
            else if (x % 41 == 12 && y % 37 == 15)
                color = new(243, 244, 215);

            int i = (y * size + x) * 4;
            rgba[i] = (byte)Math.Clamp(color.X, 0, 255);
            rgba[i + 1] = (byte)Math.Clamp(color.Y, 0, 255);
            rgba[i + 2] = (byte)Math.Clamp(color.Z, 0, 255);
            rgba[i + 3] = 255;
        }
        return new ImageResult { Width = size, Height = size, Data = rgba, Comp = ColorComponents.RedGreenBlueAlpha };
    }

    private static ImageResult ErrorHeatmap(ImageResult source, ImageResult decoded)
    {
        var pixels = new byte[source.Data.Length];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            float error = 0;
            for (int c = 0; c < 3; c++)
            {
                float delta = source.Data[i + c] - decoded.Data[i + c];
                error += delta * delta;
            }
            float t = Math.Clamp(MathF.Sqrt(error / 3) / 28, 0, 1);
            var color = Vector3.Lerp(new(9, 21, 64), new(251, 215, 72), t);
            pixels[i] = (byte)color.X;
            pixels[i + 1] = (byte)color.Y;
            pixels[i + 2] = (byte)color.Z;
            pixels[i + 3] = 255;
        }
        return new ImageResult { Width = source.Width, Height = source.Height, Data = pixels, Comp = source.Comp };
    }

    private static double Psnr(byte[] original, byte[] decoded)
    {
        double squaredError = 0;
        for (int i = 0; i < original.Length; i += 4)
        for (int c = 0; c < 3; c++)
        {
            int error = original[i + c] - decoded[i + c];
            squaredError += error * error;
        }
        return 10 * Math.Log10(255 * 255 / (squaredError / (original.Length * 0.75)));
    }
}

/// <summary>Loads its node's cooked texture onto a new material and swaps in the error heatmap on H.</summary>
internal sealed class CompressionPanel : KeyScript
{
    public Texture Source { get; private set; } = null!;
    private Texture? _heatmap;
    public bool ShowError { get; private set; }

    public override void Start()
    {
        Source = App.LoadTexture(Node.Name);
        Node.MeshRenderer!.Material = App.CreateMaterial(Vector4.One, Source);
        Node.MeshRenderer!.Material.Roughness = 1;
    }

    public override void Update(Time time)
    {
        if (!Pressed(Key.H)) return;
        bool showError = !ShowError;
        if (showError) _heatmap ??= App.LoadTexture(SurfacesScene.Heatmap(Node.Name));
        var selected = showError ? _heatmap! : Source;
        App.SetMaterialAlbedo(Node.MeshRenderer!.Material!, selected);
        ShowError = showError;
        if (!ReferenceEquals(Node.MeshRenderer!.Material!.Albedo, selected))
            throw new InvalidOperationException("The scripted texture swap did not reach the material.");
    }

    public override void Stop()
    {
        Node.MeshRenderer!.Material = null;
        _heatmap?.Dispose();
        Source?.Dispose();
    }
}
