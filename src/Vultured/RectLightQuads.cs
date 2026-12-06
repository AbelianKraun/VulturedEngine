using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// Draws each <see cref="RectLight"/> as a glowing quad: an unlit surface whose emission is the light's colour times its
/// image. The quads join the frame's render items; they are blended so they cast no sun shadow.
/// </summary>
internal sealed class RectLightQuads : IDisposable
{
    private readonly Func<Texture?, Material> _createMaterial;
    private readonly Mesh _oneSided;
    private readonly Mesh _twoSided;
    private readonly List<(Texture? Image, Material Material)> _materials = [];
    private readonly List<RenderItem> _items = [];

    /// <param name="createMaterial">Makes a black, non-reflective-as-possible material that emits the given texture.</param>
    public RectLightQuads(GraphicsDevice gd, Func<Texture?, Material> createMaterial)
    {
        _createMaterial = createMaterial;
        _oneSided = Mesh.Create(gd, Quad(twoSided: false));
        _twoSided = Mesh.Create(gd, Quad(twoSided: true));
    }

    /// <summary>The unit quad spans -1..1 in x and y and faces +z, with the image's top at +y, matching <see cref="RectLight.Up"/>.</summary>
    private static MeshData Quad(bool twoSided)
    {
        var data = new MeshData();
        var tangent = new Vector4(1, 0, 0, 1);
        data.Vertices.Add(new Vertex(new Vector3(-1, -1, 0), Vector3.UnitZ, new Vector2(0, 1), tangent));
        data.Vertices.Add(new Vertex(new Vector3(1, -1, 0), Vector3.UnitZ, new Vector2(1, 1), tangent));
        data.Vertices.Add(new Vertex(new Vector3(1, 1, 0), Vector3.UnitZ, new Vector2(1, 0), tangent));
        data.Vertices.Add(new Vertex(new Vector3(-1, 1, 0), Vector3.UnitZ, new Vector2(0, 0), tangent));
        data.Indices.AddRange([0u, 1, 2, 0, 2, 3]);
        if (twoSided)
        {
            var back = new Vector4(-1, 0, 0, 1);
            data.Vertices.Add(new Vertex(new Vector3(-1, -1, 0), -Vector3.UnitZ, new Vector2(0, 1), back));
            data.Vertices.Add(new Vertex(new Vector3(1, -1, 0), -Vector3.UnitZ, new Vector2(1, 1), back));
            data.Vertices.Add(new Vertex(new Vector3(1, 1, 0), -Vector3.UnitZ, new Vector2(1, 0), back));
            data.Vertices.Add(new Vertex(new Vector3(-1, 1, 0), -Vector3.UnitZ, new Vector2(0, 0), back));
            // Mirrored winding, so the back face points away; the image shows mirrored from behind, as through a window.
            data.Indices.AddRange([4u, 6, 5, 4, 7, 6]);
        }
        return data;
    }

    /// <summary>The frame's items followed by one quad per light. Valid until the next call.</summary>
    public ReadOnlySpan<RenderItem> Compose(ReadOnlySpan<RenderItem> items, ReadOnlySpan<RectLight> lights)
    {
        // Fewer lights than last time (e.g. after a scene change): release the quads' materials and their images.
        for (var i = _materials.Count - 1; i >= lights.Length; i--)
        {
            _materials[i].Material.Dispose();
            _materials.RemoveAt(i);
        }
        if (lights.IsEmpty) return items;
        _items.Clear();
        _items.AddRange(items);
        for (var i = 0; i < lights.Length; i++)
        {
            ref readonly var light = ref lights[i];
            var normal = Vector3.Cross(light.Right, light.Up);
            if (normal.LengthSquared() < 1e-12f) continue;
            if (i == _materials.Count || _materials[i].Image != light.Image)
            {
                var entry = (light.Image, _createMaterial(light.Image));
                if (i == _materials.Count) _materials.Add(entry);
                else
                {
                    _materials[i].Material.Dispose();
                    _materials[i] = entry;
                }
            }
            var material = _materials[i].Material;
            material.EmissiveColor = light.Color * light.Intensity;
            var model = new Matrix4x4(
                light.Right.X, light.Right.Y, light.Right.Z, 0,
                light.Up.X, light.Up.Y, light.Up.Z, 0,
                0, 0, 0, 0, // Replaced below by the unit normal.
                light.Position.X, light.Position.Y, light.Position.Z, 1);
            var unit = Vector3.Normalize(normal);
            model.M31 = unit.X;
            model.M32 = unit.Y;
            model.M33 = unit.Z;
            _items.Add(new RenderItem(light.TwoSided ? _twoSided : _oneSided, material, model));
        }
        return CollectionsMarshal.AsSpan(_items);
    }

    public void Dispose()
    {
        foreach (var (_, material) in _materials) material.Dispose();
        _oneSided.Dispose();
        _twoSided.Dispose();
    }
}
