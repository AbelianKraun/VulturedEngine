using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// The material instance station of the materials scene, built and driven from a Behaviour. Every ball follows one parent
/// material. The back row are material instances, the last an instance of the one before it; the middle row changes
/// colour and roughness per object without a material of its own, and the front row swaps a texture. One ball glows and
/// slides its stripes from script. V changes the parent, R clears the overrides and X gives every ball a separate
/// material, which looks the same and costs a draw call each.
/// </summary>
internal sealed class MaterialInstanceScript : KeyScript
{
    private const int Size = 64, Middle = 12;
    private readonly List<(Node Node, Material Material, MaterialOverrides? Overrides)> _balls = [];
    private readonly Dictionary<Node, Material> _own = [];
    private Material _parent = null!, _instance = null!;
    private Texture _stripes = null!, _dots = null!;
    private Mesh _sphere = null!;
    private Node _animated = null!;
    private bool _changed, _cleared;

    public bool Separate { get; private set; }

    public override void Start()
    {
        _sphere = App.CreateMesh(MeshData.Sphere());
        _stripes = Tile((x, _) => x % 32 < 16);
        _dots = Tile((x, y) => new Vector2(x % 32 - 15.5f, y % 32 - 15.5f).Length() < 10);
        _parent = App.CreateMaterial(new(0.85f, 0.82f, 0.75f, 1), _stripes);
        _parent.Roughness = 0.35f;
        _parent.Uv = new() { Tiling = new(3, 2) };

        _instance = App.CreateMaterialInstance(_parent);
        _instance.BaseColor = new(0.9f, 0.3f, 0.15f, 1);
        var metal = App.CreateMaterialInstance(_instance);
        metal.Metallic = 1;
        var dotted = App.CreateMaterialInstance(_parent);
        App.SetMaterialTexture(dotted, MaterialMap.Albedo, _dots);
        var toon = App.CreateMaterialInstance(_parent);
        toon.ShadingModel = ShadingModel.Toon;
        Row("Instance", 1.1f, -2.4f, [_parent, _instance, metal, dotted, toon], _ => null);

        var shared = Enumerable.Repeat(_parent, Middle).ToArray();
        Row("Override", 0.75f, 0, shared, index => new()
        {
            BaseColor = Hue(index / (float)Middle),
            Roughness = 0.1f + 0.8f * index / (Middle - 1),
        });
        _animated = _balls[^(Middle / 2)].Node;

        Row("Texture swap", 1, 2, [_parent, _parent, _parent, _parent], index => index % 2 == 0
            ? new MaterialOverrides { UvTiling = new(6, 4), UvRotation = float.DegreesToRadians(45) }
            : new MaterialOverrides { AlbedoTexture = _dots, BaseColor = Hue(0.55f + index * 0.1f) });
    }

    public override void Update(Time time)
    {
        if (!_cleared && !Separate)
        {
            var glow = 0.5f + 0.5f * MathF.Sin((float)time.Total * 3);
            App.SetMaterialOverrides(_animated, (App.GetMaterialOverrides(_animated) ?? new()) with
            {
                EmissiveColor = new Vector3(0.1f, 0.9f, 1.4f) * glow,
                UvOffset = new(0, (float)time.Total * 0.25f),
            });
        }
        if (Pressed(Key.V))
        {
            _changed = !_changed;
            _parent.BaseColor = _changed ? new(0.35f, 0.75f, 0.45f, 1) : new(0.85f, 0.82f, 0.75f, 1);
            _parent.Roughness = _changed ? 0.8f : 0.35f;
            var kept = App.GetMaterialValues(_balls[^5].Node)!.Value.Roughness;
            Log.Info(FormattableString.Invariant($"Material instance demo: parent roughness {_parent.Roughness:0.00}, instance {_instance.Roughness:0.00}, override {kept:0.00}."));
        }
        if (Pressed(Key.R))
        {
            _cleared = !_cleared;
            foreach (var (node, _, overrides) in _balls)
                if (_cleared) App.ClearMaterialOverrides(node);
                else App.SetMaterialOverrides(node, overrides);
            Log.Info($"Material instance demo: overrides {(_cleared ? "cleared" : "set")}.");
        }
        if (Pressed(Key.X)) Swap();
    }

    /// <summary>Draws each ball with a material of its own that holds the values it shows, or goes back.</summary>
    private void Swap()
    {
        Separate = !Separate;
        foreach (var (node, material, overrides) in _balls)
        {
            var renderer = App.GetMeshRenderer(node)!;
            if (!Separate)
            {
                renderer.Material = material;
                App.SetMaterialOverrides(node, _cleared ? null : overrides);
                continue;
            }
            var values = App.GetMaterialValues(node)!.Value;
            // Materials live as long as the app, so each ball keeps the one it got the first time.
            if (!_own.TryGetValue(node, out var own)) _own.Add(node, own = App.CreateMaterial(values.BaseColor, material.Albedo));
            own.BaseColor = values.BaseColor;
            App.SetMaterialAlbedo(own, renderer.Overrides?.AlbedoTexture ?? material.Albedo);
            (own.Metallic, own.Roughness, own.EmissiveColor) = (values.Metallic, values.Roughness, values.EmissiveColor);
            (own.Uv, own.ShadingModel) = (values.Uv, material.ShadingModel);
            renderer.Material = own;
            App.ClearMaterialOverrides(node);
        }
        Log.Info($"Material instance demo: {(Separate ? "one material per ball" : "one parent for every ball")}.");
    }

    private void Row(string name, float size, float z, Material[] materials, Func<int, MaterialOverrides?> overrides)
    {
        for (var index = 0; index < materials.Length; index++)
        {
            var node = Node.Add(new Node($"{name} {index + 1}", _sphere, materials[index]));
            node.Transform.Position = new((index - (materials.Length - 1) / 2f) * size * 1.25f, size / 2, z);
            node.Transform.Scale = new(size);
            var own = overrides(index);
            App.SetMaterialOverrides(node, own);
            _balls.Add((node, materials[index], own));
        }
    }

    private static Vector4 Hue(float hue)
    {
        Vector3 Wave(Vector3 phase) => new(MathF.Cos(phase.X), MathF.Cos(phase.Y), MathF.Cos(phase.Z));
        return new(new Vector3(0.5f) + 0.45f * Wave(MathF.Tau * (new Vector3(hue) + new Vector3(0, 0.33f, 0.67f))), 1);
    }

    private Texture Tile(Func<int, int, bool> light)
    {
        var pixels = new byte[Size * Size * 4];
        for (var y = 0; y < Size; y++)
        for (var x = 0; x < Size; x++)
            pixels.AsSpan((y * Size + x) * 4, 4).Fill(light(x, y) ? byte.MaxValue : (byte)110);
        for (var alpha = 3; alpha < pixels.Length; alpha += 4) pixels[alpha] = byte.MaxValue;
        return App.Own(new Texture(App.Graphics, Size, Size, pixels, srgb: true));
    }
}
