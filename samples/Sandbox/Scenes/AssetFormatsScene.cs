using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class AssetFormatsScene : DemoScene
{
    internal static readonly Guid ObjId = Guid.Parse("73c46ea7-c819-4226-8785-705958db18c0");
    internal const string Gltf = "AssetFormats/pyramid.gltf";
    internal const string Obj = "AssetFormats/pyramid.obj";
    private static readonly string[] Swatches = ["png", "jpg", "tga", "bmp"];
    private SceneRuntime _runtime = null!;

    public override string Name => "asset-formats";
    public override string Description => "Piramidi glTF e OBJ e texture PNG, JPEG, TGA e BMP.";

    protected override void OnLoad()
    {
        PlaceCamera(new(0.9f, 2.85f, 6.7f), new(0, 0.95f, 0.4f));
        Add("Ground", Shared.Ground, Paint(new(0.18f, 0.21f, 0.26f, 1), roughness: 0.85f), Vector3.Zero);
        var importers = AssetImporterRegistry.CreateDefault();
        var cooked = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        void Cook(string key)
        {
            using var output = new MemoryStream();
            NativeAssetFile.Write(output, importers.Import(Path.Combine(AppContext.BaseDirectory, "Assets", key)));
            cooked.Add(key, output.ToArray());
        }
        NativeAsset Load(string key)
        {
            using var input = new MemoryStream(cooked[key], writable: false);
            return NativeAssetFile.Read(input);
        }
        Cook(Gltf);
        Cook(Obj);
        foreach (var extension in Swatches) Cook("AssetFormats/swatch." + extension);
        _runtime = Own(new SceneRuntime(App, Scene, assets: new SceneRuntimeResources
        {
            LoadImported = Load,
            LoadImportedByGuid = guid => guid == ObjId ? Load(Obj) : throw new KeyNotFoundException(guid.ToString()),
        }));
        var group = Scene.Root.Add(new Node("Imported meshes"));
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
                new((i - 1.5f) * 1.12f, 0.5f, 2.1f), new(0.82f, 0.9f, 0.16f));
        }
    }

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
        DrawWorldLabel("glTF", new(-1.3f, 2.15f, 0));
        DrawWorldLabel("OBJ + MTL", new(1.3f, 2.15f, 0));
        for (var i = 0; i < Swatches.Length; i++)
            DrawWorldLabel(Swatches[i].ToUpperInvariant(), new((i - 1.5f) * 1.12f, 0.75f, 2.23f));
        DrawHint("M  Scambia le mesh tra i due nodi");
    }
}

internal sealed class AssetFormatScript : KeyScript
{
    private Mesh _gltf = null!;
    private Mesh _obj = null!;
    private bool _swapped;

    public override void Start()
    {
        var gltf = App.Own(App.Assets.AcquireImportedModel(AssetFormatsScene.Gltf)).Asset;
        var obj = App.Own(App.Assets.AcquireImportedModel(AssetFormatsScene.ObjId)).Asset;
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
