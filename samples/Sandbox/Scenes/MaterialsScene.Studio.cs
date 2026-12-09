using System.Numerics;
using Vultured;
using ImGuiNET;
using Silk.NET.Input;

/// <summary>
/// The layered-material studio on the back wall: clear coat, sheen, anisotropy, transmission, iridescence and
/// subsurface scattering, each a row of spheres growing the layer next to a hero model, plus a backlit leaf.
/// </summary>
internal sealed partial class MaterialsScene
{
    private readonly List<(string Title, Vector3 Position)> _studioLabels = [];
    private readonly List<(Material[] Balls, Material Hero, MaterialLayers Layers)> _rows = [];
    private Material _leaf = null!;
    private float _coat = 1, _sheen = 1, _anisotropy = 0.86f, _transmission = 0.98f, _film = 460, _scattering = 1;
    private bool _sss = true, _showControls;

    private void AddStudio()
    {
        Vector3 At(float x, float y, float z) => StudioOrigin + new Vector3(x, y, z);

        var backdrop = Paint(new Vector4(0, 0, 0, 1), roughness: 1);
        backdrop.EmissiveColor = new Vector3(0.020f, 0.025f, 0.040f);
        var top = StudioOrigin.Y + 4.1f;
        Add("Studio background", Shared.Cube, backdrop, new Vector3(0, top / 2, StudioOrigin.Z - 2.7f), new Vector3(17, top, 0.2f));
        Add("Studio floor", Shared.Ground, Paint(new Vector4(0.06f, 0.065f, 0.08f, 1), roughness: 0.9f), new Vector3(0, 0, -20));

        var paint = new MaterialLayers { ClearCoat = 1, ClearCoatRoughness = 0.12f, ClearCoatNormalStrength = 0.1f };
        var velvet = new MaterialLayers { SheenColor = new Vector3(0.84f, 0.21f, 0.58f), SheenRoughness = 0.57f };
        var steel = new MaterialLayers { Anisotropy = 0.94f, AnisotropyRotation = 0.7f };
        var glass = new MaterialLayers
        {
            Transmission = 0.98f, Thickness = 0.65f, IndexOfRefraction = 1.48f,
            AttenuationColor = new Vector3(0.34f, 0.82f, 0.95f), AttenuationDistance = 1.4f,
        };
        var bubble = new MaterialLayers
        {
            Transmission = 0.94f, IndexOfRefraction = 1, Iridescence = 1,
            IridescenceIndexOfRefraction = 1.33f, IridescenceThicknessMaximum = 460,
        };
        var skin = new MaterialLayers { Subsurface = true };

        var head = Own(Mesh.Create(Device, MeshData.Capsule(0.50f, 1.38f)));
        var clearCoat = Row("Clear coat", "Car paint", At(-3.45f, 2.29f, 0),
            new Vector3(0.49f, 0.025f, 0.047f), paint, roughness: 0.43f, maps: new MaterialLayerMaps(ClearCoatNormal: Shared.Bumps));
        clearCoat.Transform.Scale = new Vector3(1.41f, 0.88f, 1.28f);
        Row("Sheen", "Velvet", At(3.45f, 2.29f, 0),
            new Vector3(0.135f, 0.018f, 0.067f), velvet, roughness: 0.76f);
        Row("Anisotropy", "Brushed steel", At(-3.45f, -0.10f, 0),
            new Vector3(0.59f, 0.66f, 0.71f), steel, metallic: 0.98f, roughness: 0.32f);
        Row("Transmission", "Glass", At(3.45f, -0.10f, 0),
            new Vector3(0.76f, 0.94f, 0.96f), glass, roughness: 0.10f);
        Row("Iridescence", "Soap bubble", At(-3.45f, -2.49f, 0),
            Vector3.One, bubble, roughness: 0.085f);
        var skinRow = Row("Subsurface scattering", "Skin", At(3.45f, -2.49f, 0),
            new Vector3(0.62f, 0.24f, 0.13f), skin, roughness: 0.47f, heroMesh: head);

        var skinPosition = skinRow.Transform.Position;
        Add("Nose", Shared.Sphere, skinRow.MeshRenderer!.Material!, skinPosition + new Vector3(0, -0.03f, 0.44f), new Vector3(0.22f, 0.30f, 0.35f));
        for (var side = -1; side <= 1; side += 2)
            Add("Ear", Shared.Sphere, skinRow.MeshRenderer!.Material!, skinPosition + new Vector3(side * 0.46f, -0.01f, 0), new Vector3(0.25f, 0.40f, 0.29f));

        var leafPlane = Own(Mesh.Create(Device, MeshData.Plane()));
        _leaf = Paint(new Vector4(0.30f, 0.61f, 0.18f, 1), roughness: 0.70f, albedo: LeafTexture());
        _leaf.AlphaMode = AlphaMode.Mask;
        _leaf.Layers = new MaterialLayers
        {
            Transmission = 0.98f, Thickness = 0.028f, ThinTransmission = true, DoubleSided = true,
            AttenuationColor = new Vector3(0.46f, 0.94f, 0.18f), AttenuationDistance = 0.12f,
        };
        var leaf = Add("Backlit leaf", leafPlane, _leaf, At(5.78f, -0.08f, 0.12f), new Vector3(0.66f, 1, 0.89f));
        leaf.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(-0.2f, MathF.PI / 2.5f, 0.13f);
        _studioLabels.Add(("Leaf", At(5.78f, -0.89f, 0.12f)));
        AddPointLight(At(5.85f, 0.02f, -0.45f), new Vector3(3.2f, 3.0f, 1.7f), 1.25f);

        Stripes(At(3.47f, -0.10f, -0.85f));
        Stripes(At(-3.38f, -2.49f, -0.85f));
        AddAreaLight(At(-2.2f, 3.07f, 3.05f), new Vector3(1.55f, 0, 0),
            new Vector3(0, -0.27f, 0), new Vector3(1, 0.87f, 0.76f), 8, 14);
        AddAreaLight(At(4.5f, -1.05f, 3.35f), new Vector3(0.25f, 0, 0),
            new Vector3(0, -0.90f, 0), new Vector3(0.46f, 0.65f, 1), 5, 11);
        Scene.Rendering.SubsurfaceRadius = 0.25f;
        ApplyControls();
    }

    private Node Row(string title, string model, Vector3 center, Vector3 rgb, MaterialLayers layers,
        float metallic = 0, float roughness = 0.5f, Mesh? heroMesh = null, MaterialLayerMaps? maps = null)
    {
        _studioLabels.Add((title, center + new Vector3(0, 0.83f, 0)));
        var balls = new Material[3];
        for (var i = 0; i < balls.Length; i++)
        {
            var position = center + new Vector3(-2.05f + 1.02f * i, 0, 0);
            balls[i] = Paint(new Vector4(rgb, 1), metallic, roughness);
            Add(title + " " + (i + 1), Shared.Sphere, balls[i], position, new Vector3(0.75f));
        }
        var heroPosition = center + new Vector3(1.36f, 0, 0.05f);
        var hero = Own(Renderer.CreateMaterial(Shared.White, new Vector4(rgb, 1), layerMaps: maps));
        hero.Metallic = metallic;
        hero.Roughness = roughness;
        var node = Add(model, heroMesh ?? Shared.Sphere, hero, heroPosition, new Vector3(heroMesh is null ? 1.27f : 0.91f));
        _studioLabels.Add((model, heroPosition - new Vector3(0, 0.80f, 0)));
        _rows.Add((balls, hero, layers));
        return node;
    }

    private Texture LeafTexture()
    {
        const int size = 96;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var v = (y + 0.5f) / size;
            var u = MathF.Abs((x + 0.5f) / size - 0.5f);
            var width = 0.45f * MathF.Pow(MathF.Sin(v * MathF.PI), 0.7f);
            var ridge = MathF.Abs(MathF.Sin((v + 0.58f * u) * 29f));
            var vein = u < 0.017f || (ridge < 0.13f && u < width * 0.9f);
            var veinColor = vein ? 64 : 0;
            var index = (y * size + x) * 4;
            pixels[index] = (byte)(56 + veinColor);
            pixels[index + 1] = (byte)(142 + veinColor);
            pixels[index + 2] = (byte)(42 + veinColor / 3);
            pixels[index + 3] = u < width ? byte.MaxValue : (byte)0;
        }
        return Own(new DynamicTexture(Device, size, size, pixels, srgb: true, name: "Leaf blade and veins"));
    }

    /// <summary>Ten glowing bars behind a row, so the glass and the bubbles have something to refract.</summary>
    private void Stripes(Vector3 center)
    {
        Vector3[] colors = [new(0.12f, 0.49f, 0.86f), new(0.90f, 0.43f, 0.10f), new(0.91f, 0.84f, 0.68f)];
        for (var i = 0; i < 10; i++)
        {
            var material = Paint(new Vector4(0, 0, 0, 1));
            material.EmissiveColor = colors[i % colors.Length] * 0.80f;
            Add("Refraction target", Shared.Cube, material, center + new Vector3((i - 4.5f) * 0.39f, 0, 0),
                new Vector3(0.13f, 0.94f, 0.08f));
        }
    }

    private void ApplyControls()
    {
        for (var row = 0; row < _rows.Count; row++)
        {
            var (balls, hero, layers) = _rows[row];
            for (var i = 0; i < balls.Length; i++)
                balls[i].Layers = Variant(row, layers, i * 0.5f);
            hero.Layers = Variant(row, layers, 1);
        }
        _leaf.Layers = _leaf.Layers with { Transmission = _transmission };
        Scene.Rendering.SubsurfaceStrength = _scattering;
    }

    private MaterialLayers Variant(int row, MaterialLayers layers, float scale) => row switch
    {
        0 => layers with { ClearCoat = _coat * scale },
        1 => layers with { SheenColor = layers.SheenColor * (_sheen * scale) },
        2 => layers with { Anisotropy = _anisotropy * scale },
        3 => layers with { Transmission = _transmission, Thickness = layers.Thickness * scale },
        4 => layers with { IridescenceThicknessMaximum = _film * (0.32f + 0.68f * scale) },
        _ => layers with { Subsurface = _sss && scale > 0 },
    };

    private void StudioKeyDown(Key key)
    {
        if (key == Key.L) _showControls = !_showControls;
        if (key == Key.K)
        {
            _sss = !_sss;
            ApplyControls();
        }
    }

    /// <summary>Row and model names up close; from farther away one title, so the labels do not pile up.</summary>
    private void DrawStudioLabels()
    {
        if (Vector3.Distance(Scene.MainCamera.Position, StudioOrigin) > 17)
        {
            DrawWorldLabel("LAYERED MATERIALS", StudioOrigin + new Vector3(0, 3.55f, 0));
            return;
        }
        foreach (var (title, position) in _studioLabels) DrawWorldLabel(title, position, 17);
    }

    private void DrawStudioControls()
    {
        if (!_showControls || Options.Deterministic) return;
        ImGui.SetNextWindowSize(new Vector2(365, 0), ImGuiCond.FirstUseEver);
        var changed = false;
        if (ImGui.Begin("Layered materials", ref _showControls))
        {
            changed |= ImGui.SliderFloat("Clear coat", ref _coat, 0, 1);
            changed |= ImGui.SliderFloat("Sheen", ref _sheen, 0, 1);
            changed |= ImGui.SliderFloat("Anisotropy", ref _anisotropy, -0.99f, 0.99f);
            changed |= ImGui.SliderFloat("Transmission", ref _transmission, 0, 1);
            changed |= ImGui.SliderFloat("Film (nm)", ref _film, 60, 700);
            changed |= ImGui.SliderFloat("Scattering", ref _scattering, 0, 1);
            changed |= ImGui.Checkbox("Skin SSS", ref _sss);
        }
        ImGui.End();
        if (changed) ApplyControls();
    }
}
