using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// The materials gallery. PBR basics stand in the middle: a metallic-roughness grid of spheres, a normal-mapped cube,
/// glass, the round primitives, a squashed sphere for the normal matrix and the glTF pyramid from the asset manager.
/// A material shared by three objects and changed by a Behaviour stands on the left, glTF and OBJ imports with PNG,
/// JPEG, TGA and BMP swatches on the right, GLSL custom shaders behind, and the layered-material studio is the back wall. Tiled, scrolling and
/// triplanar textures stand in a yard of their own to the right, out of the overview, and material instances in one to
/// the left, with an imported model that has vertex colors, variants and the glTF material extensions beyond them.
/// Shader assets, .shader.glsl files with declared parameters, have a yard past the textures, and glass that crosses,
/// which shows the two transparency modes, one past them.
/// </summary>
internal sealed partial class MaterialsScene : DemoScene
{
    internal static readonly Guid ImportedObjId = Guid.Parse("73c46ea7-c819-4226-8785-705958db18c0");
    internal const string ImportedGltf = "AssetFormats/pyramid.gltf";
    internal const string ImportedObj = "AssetFormats/pyramid.obj";
    internal const string ExtendedGltf = "AssetFormats/materials.gltf";
    private static readonly string[] Swatches = ["png", "jpg", "tga", "bmp"];

    private static readonly Vector3 SharedOrigin = new(-6.3f, 0, -2);
    private static readonly Vector3 AssetsOrigin = new(6.3f, 0, -2.4f);
    private static readonly Vector3 ShadersOrigin = new(0, 0, -5);
    private static readonly Vector3 StudioOrigin = new(0, 4.4f, -11);
    private static readonly Vector3 MappingOrigin = new(30, 0, 0);
    private static readonly Vector3 InstancesOrigin = new(-30, 0, 0);
    private static readonly Vector3 ModelOrigin = new(-60, 0, 0);
    private static readonly Vector3 ShaderAssetsOrigin = new(60, 0, 0);
    private static readonly Vector3 GlassOrigin = new(90, 0, 0);
    private const int GlassView = 10;

    /// <summary>Camera views: 0 the overview, then one per station (PBR, shared, imports, shaders, studio, texture mapping, instances, model import, shader assets, crossing glass).</summary>
    private static readonly (Vector3 Position, Vector3 Target, float? FieldOfView)[] Views =
    [
        (new(0, 4.6f, 8.6f), new(0, 1.9f, -4), null),
        (new(3.2f, 2.2f, 4.2f), new(0, 0.4f, 0), null),
        (SharedOrigin + new Vector3(3, 2.6f, 6), SharedOrigin + new Vector3(0, 0.8f, 0), null),
        (AssetsOrigin + new Vector3(0.9f, 2.85f, 6.7f), AssetsOrigin + new Vector3(0, 0.95f, 0.4f), null),
        (ShadersOrigin + new Vector3(0, 3.6f, 4.2f), ShadersOrigin + new Vector3(0, 0.9f, 0), null),
        (StudioOrigin + new Vector3(0, 0, 13), StudioOrigin, 0.64f),
        (MappingOrigin + new Vector3(0, 3.4f, 8.2f), MappingOrigin + new Vector3(0, 0.8f, 0), null),
        (InstancesOrigin + new Vector3(0, 4.4f, 6.4f), InstancesOrigin + new Vector3(0, 0.4f, -0.3f), null),
        (ModelOrigin + new Vector3(0, 1.7f, 5.8f), ModelOrigin + new Vector3(0, 0.6f, 0), null),
        (ShaderAssetsOrigin + new Vector3(0, 3.2f, 7.6f), ShaderAssetsOrigin + new Vector3(0, 0.8f, 0), null),
        (GlassOrigin + new Vector3(0, 2.2f, 6.2f), GlassOrigin + new Vector3(0, 1.15f, 0), null),
    ];

    private SceneRuntime _runtime = null!;
    private TextureMappingScript _mapping = null!;
    private MaterialInstanceScript _instances = null!;
    private ModelImportScript _model = null!;
    private ShaderStationScript _shaderAssets = null!;
    private GlassStationScript _glass = null!;
    private float _fieldOfView;
    private int _view;

    public override string Name => "materials";
    public override string Description =>
        "PBR grid, glass and primitives, a shared material, glTF/OBJ and image imports, GLSL shaders, layered materials, tiled, scrolling and triplanar textures, material instances with per-object overrides, an imported model with vertex colors, variants and glTF material extensions, shader assets, and crossing glass in both transparency modes.";

    protected override void OnLoad()
    {
        _fieldOfView = Scene.MainCamera.FieldOfView;
        Scene.Lighting = Lighting.Default with { CloudCoverage = 0 };
        SetSun(new Vector3(0.65f, -0.75f, -0.7f), new Vector3(3.2f, 3f, 2.8f));
        Scene.Rendering.ScreenSpace.AmbientOcclusion = true;
        Scene.Rendering.ScreenSpace.Reflections = true;
        AddGround();
        AddBasics();
        _runtime = Own(new SceneRuntime(App, Scene, assets: CookImports()));
        AddSharedMaterial();
        AddImports();
        AddShaders();
        AddStudio();
        AddTextureMapping();
        AddMaterialInstances();
        AddModelImport();
        AddShaderAssets();
        AddGlass();
        ShowView(0);
    }

    private void ShowView(int index)
    {
        _view = index;
        var (position, target, fieldOfView) = Views[index];
        Scene.MainCamera.FieldOfView = fieldOfView ?? _fieldOfView;
        PlaceCamera(position, target);
    }

    private void AddBasics()
    {
        // A row of spheres going from matte to mirror-like, plastic in front and metal behind.
        for (var i = 0; i < 5; i++)
        foreach (var metallic in (ReadOnlySpan<float>)[0f, 1f])
            Add($"Ball {i} m{metallic}", Shared.Sphere,
                Paint(new Vector4(0.95f, 0.7f, 0.3f, 1), metallic, 1f - i / 4f * 0.9f),
                new Vector3(-2f + i, 0.35f, 2.6f - metallic * 0.9f), new Vector3(0.7f));

        var bumpy = Own(Renderer.CreateMaterial(Shared.Checker, normalMap: Shared.Bumps));
        bumpy.Roughness = 0.35f;
        Add("Normal-mapped cube", Shared.Cube, bumpy, new Vector3(0, 0.5f, 0));

        // Two overlapping glass panes: they must blend in back-to-front order from any side.
        foreach (var (z, tint) in (ReadOnlySpan<(float, Vector4)>)
                 [(1.2f, new Vector4(0.2f, 0.8f, 0.4f, 0.45f)), (1.7f, new Vector4(0.9f, 0.3f, 0.8f, 0.45f))])
        {
            var glass = Paint(tint, roughness: 0.1f);
            glass.AlphaMode = AlphaMode.Blend;
            Add("Glass", Shared.Cube, glass, new Vector3(2.6f, 0.6f, z), new Vector3(1.2f, 1.2f, 0.05f));
        }

        // Squashed in Y and stretched in X: with the model matrix as normal matrix its shading would look flat;
        // with the inverse-transpose it stays smooth.
        Add("Stretched sphere", Shared.Sphere, Paint(new Vector4(0.3f, 0.6f, 0.95f, 1), roughness: 0.3f),
            new Vector3(0.5f, 0.3f, 1.15f), new Vector3(1.2f, 0.3f, 0.45f));

        // The round primitives in a row behind the cube, each resting on the ground.
        var primitives = new (string Name, MeshData Data, float Height, Vector4 Color, float Metallic, float Roughness, float X)[]
        {
            ("Cylinder", MeshData.Cylinder(), 1f, new Vector4(0.2f, 0.7f, 0.9f, 1), 0f, 0.4f, -1.5f),
            ("Cone", MeshData.Cone(), 1f, new Vector4(0.3f, 0.85f, 0.3f, 1), 0f, 0.6f, 0f),
            ("Capsule", MeshData.Capsule(radius: 0.3f, height: 1.2f), 1.2f, new Vector4(0.9f, 0.8f, 0.2f, 1), 1f, 0.3f, 1.5f),
        };
        foreach (var (name, data, height, color, metallic, roughness, x) in primitives)
            Add(name, Own(Mesh.Create(Device, data)), Paint(color, metallic, roughness), new Vector3(x, height / 2, -1.8f));

        // The pyramid comes from the asset cache; disposing the manager frees it with the scene.
        var assets = Own(new AssetManager(Device, Renderer));
        var pyramidPath = Path.Combine(AppContext.BaseDirectory, "Assets", "pyramid.gltf");
        var pyramid = Own(assets.AcquireModel(pyramidPath)).Asset;
        pyramid.Root.Transform.Position = new Vector3(-2f, 0, 0.6f);
        Scene.Root.Add(pyramid.Root);

        // The manager also resolves scene keys: a second gold tip built from "path#Tip".
        var tip = Scene.Root.Add(new Node("Resolved tip", assets.ResolveMesh(pyramidPath + "#Tip"), assets.ResolveMaterial(pyramidPath + "#Tip")));
        tip.Transform.Position = new Vector3(-3.2f, 0.2f, 0.6f);
        tip.Transform.Scale = new Vector3(0.35f);
    }

    private void AddSharedMaterial()
    {
        var group = Scene.Root.Add(new Node("Shared material"));
        group.Transform.Position = SharedOrigin;
        group.Add(new Node("Sphere", Shared.Sphere, null)).Transform.Position = new(-2.2f, 1, 0);
        group.Add(new Node("Cube", Shared.Cube, null)).Transform.Position = new(0, 1, 0);
        group.Add(new Node("Second sphere", Shared.Sphere, null)).Transform.Position = new(2.2f, 1, 0);
        _runtime.App.AddBehaviour<SharedMaterialScript>(group);
    }

    private void AddTextureMapping()
    {
        var group = Scene.Root.Add(new Node("Texture mapping"));
        group.Transform.Position = MappingOrigin;
        _mapping = _runtime.App.AddBehaviour<TextureMappingScript>(group);
        Add("Texture mapping floor", Shared.Cube, Paint(new Vector4(0.34f, 0.36f, 0.38f, 1), roughness: 0.9f),
            MappingOrigin - new Vector3(0, 0.05f, 0), new Vector3(16, 0.1f, 10));
    }

    private void AddMaterialInstances()
    {
        var group = Scene.Root.Add(new Node("Material instances"));
        group.Transform.Position = InstancesOrigin;
        _instances = _runtime.App.AddBehaviour<MaterialInstanceScript>(group);
        Add("Material instances floor", Shared.Cube, Paint(new Vector4(0.34f, 0.36f, 0.38f, 1), roughness: 0.9f),
            InstancesOrigin - new Vector3(0, 0.05f, 0), new Vector3(16, 0.1f, 10));
    }

    private void AddModelImport()
    {
        var group = Scene.Root.Add(new Node("Model import"));
        group.Transform.Position = ModelOrigin;
        _model = _runtime.App.AddBehaviour<ModelImportScript>(group);
        _runtime.App.AddBehaviour<ModelExportScript>(group);
        Add("Model import floor", Shared.Cube, Paint(new Vector4(0.34f, 0.36f, 0.38f, 1), roughness: 0.9f),
            ModelOrigin - new Vector3(0, 0.05f, 0), new Vector3(16, 0.1f, 10));
    }

    private void AddShaderAssets()
    {
        var group = Scene.Root.Add(new Node("Shader assets"));
        group.Transform.Position = ShaderAssetsOrigin;
        _shaderAssets = _runtime.App.AddBehaviour<ShaderStationScript>(group);
        Add("Shader assets floor", Shared.Cube, Paint(new Vector4(0.34f, 0.36f, 0.38f, 1), roughness: 0.9f),
            ShaderAssetsOrigin - new Vector3(0, 0.05f, 0), new Vector3(16, 0.1f, 10));
    }

    private void AddGlass()
    {
        var group = Scene.Root.Add(new Node("Crossing glass"));
        group.Transform.Position = GlassOrigin;
        _glass = _runtime.App.AddBehaviour<GlassStationScript>(group);
        Add("Crossing glass floor", Shared.Cube, Paint(new Vector4(0.34f, 0.36f, 0.38f, 1), roughness: 0.9f),
            GlassOrigin - new Vector3(0, 0.05f, 0), new Vector3(16, 0.1f, 10));
        Add("Crossing glass wall", Shared.Cube, Paint(new Vector4(0.75f, 0.75f, 0.72f, 1), roughness: 0.9f, albedo: Shared.Checker),
            GlassOrigin + new Vector3(0, 1.5f, -3.4f), new Vector3(11, 3, 0.1f));
    }

    /// <summary>Cooks the glTF and OBJ pyramids and the four image swatches to native assets the runtime loads.</summary>
    private SceneRuntimeResources CookImports()
    {
        var importers = AssetImporterRegistry.CreateDefault();
        var cooked = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        void Cook(string key, ModelImportSettings? model = null)
        {
            using var output = new MemoryStream();
            NativeAssetFile.Write(output, importers.Import(Path.Combine(AppContext.BaseDirectory, "Assets", key), new ImportRecipe(Model: model)));
            cooked.Add(key, output.ToArray());
        }
        NativeAsset Load(string key)
        {
            using var input = new MemoryStream(cooked[key], writable: false);
            return NativeAssetFile.Read(input);
        }
        Cook(ImportedGltf);
        Cook(ImportedObj);
        Cook(ExtendedGltf, new() { Weld = true, OptimizeOrder = true, ImportAnimations = false });
        foreach (var extension in Swatches) Cook("AssetFormats/swatch." + extension);
        // The files of the working copy, so saving one reloads it.
        var shaders = ShaderDirectory();
        return new SceneRuntimeResources
        {
            ShaderSource = key => (Path.Combine(shaders, Path.GetFileName(key)), null),
            LoadImported = Load,
            LoadImportedByGuid = guid => guid == ImportedObjId ? Load(ImportedObj) : throw new KeyNotFoundException(guid.ToString()),
        };
    }

    private void AddImports()
    {
        var group = Scene.Root.Add(new Node("Imported meshes"));
        group.Transform.Position = AssetsOrigin;
        group.Add(new Node("glTF")).Transform.Position = new(-1.3f, 0.45f, 0);
        group.Add(new Node("OBJ")).Transform.Position = new(1.3f, 0.45f, 0);
        _runtime.App.AddBehaviour<AssetFormatScript>(group);

        for (var i = 0; i < Swatches.Length; i++)
        {
            var extension = Swatches[i];
            var swatch = (TextureAsset)_runtime.App.Assets.LoadImported("AssetFormats/swatch." + extension);
            using var stream = swatch.Open();
            var texture = Own(Texture.FromStream(Device, stream, true, null, extension));
            Add(extension, Shared.Cube, Paint(Vector4.One, roughness: 0.8f, albedo: texture),
                AssetsOrigin + new Vector3((i - 1.5f) * 1.12f, 0.5f, 2.1f), new(0.82f, 0.9f, 0.16f));
        }
    }

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
        UpdateShaders();
        DrawWorldLabel("SHARED MATERIAL", SharedOrigin + new Vector3(0, 2.05f, 0));
        DrawWorldLabel("glTF", AssetsOrigin + new Vector3(-1.3f, 2.15f, 0));
        DrawWorldLabel("OBJ + MTL", AssetsOrigin + new Vector3(1.3f, 2.15f, 0));
        for (var i = 0; i < Swatches.Length; i++)
            DrawWorldLabel(Swatches[i].ToUpperInvariant(), AssetsOrigin + new Vector3((i - 1.5f) * 1.12f, 0.75f, 2.23f));
        DrawWorldLabel("UV " + _mapping.WallLabel, MappingOrigin + new Vector3(-4.6f, 2.45f, -0.6f));
        DrawWorldLabel(_mapping.RockLabel, MappingOrigin + new Vector3(0, 2.6f, -0.7f));
        DrawWorldLabel("TILED CUTOUT", MappingOrigin + new Vector3(4.7f, 2.25f, 0.4f));
        DrawWorldLabel(_instances.Separate ? "ONE MATERIAL PER BALL" : "INSTANCES OF ONE PARENT", InstancesOrigin + new Vector3(0, 1.5f, -2.4f));
        DrawWorldLabel("PER-OBJECT OVERRIDES", InstancesOrigin + new Vector3(0, 1.15f, 0));
        DrawWorldLabel("SWAPPED TEXTURES", InstancesOrigin + new Vector3(0, 1.4f, 2));
        DrawWorldLabel(_model.VertexColors ? "VERTEX COLORS" : "VERTEX COLORS OFF", ModelOrigin + new Vector3(-3.6f, 1.45f, 0));
        DrawWorldLabel("VARIANT: " + _model.Variant, ModelOrigin + new Vector3(-1.4f, 1.75f, 0));
        DrawWorldLabel(FormattableString.Invariant($"{_model.Report.Triangles} TRIANGLES, {_model.Report.Materials.Length} MATERIALS"), ModelOrigin + new Vector3(2, 1.75f, 0));
        DrawWorldLabel("DISSOLVE PER OBJECT", ShaderAssetsOrigin + new Vector3(0, 1.45f, 2.2f));
        DrawWorldLabel(_shaderAssets.Changed ? "HOLOGRAM WITHOUT LINES" : "SCROLLING HOLOGRAM", ShaderAssetsOrigin + new Vector3(-2.45f, 2.5f, -0.4f));
        DrawWorldLabel("VERTEX WOBBLE", ShaderAssetsOrigin + new Vector3(2.7f, 2.3f, -0.4f));
        DrawWorldLabel(_glass.Weighted ? "AVERAGED PER PIXEL" : "SORTED BY CENTRE", GlassOrigin + new Vector3(0, 3.35f, -3.4f));
        DrawStudioLabels();
        if (_view == 8) DrawHint("0-9 Views   V Next variant   B Vertex colors   G Export as glTF");
        else if (_view == 7) DrawHint("0-9 Views   V Change the parent   R Clear the overrides   X One material per ball");
        else if (_view == 9) DrawHint("0-9 Views   E Hologram lines and wobble");
        else if (_view == GlassView) DrawHint($"0-9 Views   O Transparency {(_glass.Weighted ? "WEIGHTED" : "SORTED")}");
        else DrawHint($"0-9 Views   U Wall UV   J Triplanar   N Shared colour   M Swap meshes   L Layer sliders   K Skin SSS {(_sss ? "ON" : "OFF")}   " +
            $"C CRT {(_crt.Enabled ? "ON" : "OFF")}   H {(_crt.Stage == CustomPostStage.BeforeToneMapping ? "HDR" : "LDR")}   " +
            $"P Dissolve {(_animateDissolve ? "ON" : "PAUSED")}");
        DrawStudioControls();
    }

    public override void KeyDown(Key key)
    {
        if (key is >= Key.Number0 and <= Key.Number9) ShowView(key - Key.Number0);
        if (key == Key.T) ShowView(GlassView);
        ShaderKeyDown(key);
        StudioKeyDown(key);
    }
}

/// <summary>Registers one material for every child of its node and swaps its colour and roughness on N.</summary>
internal sealed class SharedMaterialScript : KeyScript
{
    private const string Asset = "Showroom";
    private bool _warm;

    public override void Start()
    {
        var material = App.CreateMaterial(new Vector4(0.08f, 0.43f, 0.62f, 1));
        material.Metallic = 0.25f;
        material.Roughness = 0.24f;
        App.Materials.Register(Asset, material);
        foreach (var child in Node.Children) App.Materials.Assign(child, Asset);
    }

    public override void Update(Time time)
    {
        if (!Pressed(Key.N)) return;
        _warm = !_warm;
        var shared = App.Materials.Get(Asset)!;
        shared.BaseColor = _warm ? new(0.92f, 0.32f, 0.07f, 1) : new(0.08f, 0.43f, 0.62f, 1);
        shared.Roughness = _warm ? 0.65f : 0.24f;
    }

    public override void Stop()
    {
        foreach (var child in Node.Children) App.Materials.Assign(child, null);
        App.Materials.Remove(Asset);
    }
}

/// <summary>Puts the imported glTF and OBJ meshes on its two children and swaps them on M.</summary>
internal sealed class AssetFormatScript : KeyScript
{
    private Mesh _gltf = null!;
    private Mesh _obj = null!;
    private bool _swapped;

    public override void Start()
    {
        var gltf = App.Own(App.Assets.AcquireImportedModel(MaterialsScene.ImportedGltf)).Asset;
        var obj = App.Own(App.Assets.AcquireImportedModel(MaterialsScene.ImportedObjId)).Asset;
        var left = FirstMesh(gltf.Root);
        var right = FirstMesh(obj.Root);
        _gltf = left.MeshRenderer!.Mesh!;
        _obj = right.MeshRenderer!.Mesh!;
        Node.Children[0].Transform.Scale = Node.Children[1].Transform.Scale = new(1.65f);
        Node.Children[0].AddMeshRenderer(_gltf, left.MeshRenderer!.Material);
        Node.Children[1].AddMeshRenderer(_obj, right.MeshRenderer!.Material);
    }

    private static Node FirstMesh(Node node) => node.MeshRenderer?.Mesh is not null ? node
        : node.Children.SelectMany(Descendants).First(child => child.MeshRenderer?.Mesh is not null);

    private static IEnumerable<Node> Descendants(Node node)
    {
        yield return node;
        foreach (var child in node.Children.SelectMany(Descendants)) yield return child;
    }

    public override void Update(Time time)
    {
        if (!Pressed(Key.M)) return;
        _swapped = !_swapped;
        var (left, right) = (App.GetMeshRenderer(Node.Children[0])!, App.GetMeshRenderer(Node.Children[1])!);
        left.Mesh = _swapped ? _obj : _gltf;
        right.Mesh = _swapped ? _gltf : _obj;
        if (ReferenceEquals(left.Mesh, _obj) && ReferenceEquals(right.Mesh, _gltf))
            Log.Info("Asset format demo: mesh swap completed.");
    }

    public override void Stop()
    {
        foreach (var child in Node.Children) child.Components = child.Components! with { MeshRenderer = null };
    }
}
