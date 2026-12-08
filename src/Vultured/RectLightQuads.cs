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
        _oneSided = Mesh.Create(gd, RectLightQuad.Mesh(twoSided: false));
        _twoSided = Mesh.Create(gd, RectLightQuad.Mesh(twoSided: true));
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
            if (RectLightQuad.World(in light) is not { } model) continue;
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
