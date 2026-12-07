using System.Diagnostics;
using System.Numerics;
using Vultured;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.Vulkan;
using StbImageSharp;

internal sealed class CompressedTexturesScene : DemoScene
{
    private static readonly string[] Samples = ["rgba8.ktx2", "bc1.ktx2", "bc7.ktx2"];
    private static readonly Format[] Formats = [Format.R8G8B8A8Srgb, Format.BC1RgbSrgbBlock, Format.BC7SrgbBlock];
    private static readonly string[] Labels = ["RGBA8 / sorgente", "BC1 / 4 bpp", "BC7 / 8 bpp"];
    private SceneRuntime? _runtime;
    private readonly CompressionPanel[] _panels = new CompressionPanel[3];
    private readonly double[] _psnr = new double[3];
    private readonly double[] _cookMs = new double[3];
    private readonly Ktx2UploadStats[] _uploads = new Ktx2UploadStats[3];
    private int _size;

    public override string Name => "compressed-textures";
    public override string Description => "Tre pannelli mostrano la stessa texture in RGBA8, BC1 e BC7.";
    public override bool FreeCamera => false;

    protected override void OnLoad()
    {
        _size = Options.TextureBenchmark ? 2048 : 512;
        var source = CreateImage(_size);
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (int i = 0; i < Samples.Length; i++)
        {
            using var stream = new MemoryStream();
            long start = Stopwatch.GetTimestamp();
            CookedTexture.Write(stream, source, Formats[i]);
            _cookMs[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            assets[Samples[i]] = stream.ToArray();

            stream.Position = 0;
            var decoded = CookedTexture.Read(stream);
            _psnr[i] = Psnr(source.Data, decoded.Data);
            using var heatmap = new MemoryStream();
            CookedTexture.Write(heatmap, ErrorHeatmap(source, decoded), Format.R8G8B8A8Srgb);
            assets[Heatmap(Samples[i])] = heatmap.ToArray();
        }

        PlaceCamera(new(0, 0, 8), Vector3.Zero);
        Scene.MainCamera.Projection = ProjectionMode.Orthographic;
        Scene.MainCamera.OrthographicSize = 2.45f;
        SetSun(new Vector3(0, -0.3f, -1), new Vector3(2.8f));
        Scene.Lighting = new Lighting(new Vector3(0.028f, 0.043f, 0.075f), new Vector3(0.055f, 0.072f, 0.095f),
            new Vector3(0.03f, 0.04f, 0.065f)) { CloudCoverage = 0, ShadowDistance = 0 };
        Scene.Rendering.BloomStrength = 0;
        Scene.Rendering.LensFlareStrength = 0;
        Scene.Rendering.GodRayStrength = 0;

        _runtime = Own(new SceneRuntime(App, Scene, assets: new()
        {
            OpenTextureAsset = (key, _, _) => new MemoryStream(assets[key], writable: false),
        }));
        var quad = Own(Mesh.Create(Device, MeshData.Plane(2.45f)));
        for (int i = 0; i < Samples.Length; i++)
        {
            var node = Scene.Root.Add(new Node(Samples[i], quad, null));
            node.Transform.Position = new((i - 1) * 2.72f, 0.05f, 0);
            node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
            _panels[i] = _runtime.App.AddBehaviour<CompressionPanel>(node);
            _uploads[i] = Device.TextureUploads;
            var texture = node.MeshRenderer!.Material!.Albedo;
            Log.Info(FormattableString.Invariant(
                $"Texture comparison {_size}x{_size} {Labels[i]}: {texture.PixelFormat}, {texture.MipLevels} mips, {texture.GpuBytes} GPU bytes, cook {_cookMs[i]:F2} ms, load {_uploads[i].LastLoadMilliseconds:F2} ms, GPU {_uploads[i].LastGpuMilliseconds:F3} ms, PSNR {_psnr[i]:F2} dB"));
        }
    }

    public override void Update(float deltaSeconds)
    {
        _runtime!.Update(Time);
        for (int i = 0; i < Labels.Length; i++)
        {
            float x = (i - 1) * 2.72f;
            DrawWorldLabel(Labels[i], new(x, 1.65f, 0), 22);
            string details = i == 0 ? "Riferimento"
                : FormattableString.Invariant($"{_psnr[i]:F1} dB PSNR");
            DrawWorldLabel(details, new(x, -1.42f, 0), 17);
        }
        DrawHint(_panels[0].ShowError ? "H  Mostra texture   |   Errore crescente dal blu al giallo"
            : "H  Mostra mappa d'errore");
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
        if (showError) _heatmap ??= App.LoadTexture(CompressedTexturesScene.Heatmap(Node.Name));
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
