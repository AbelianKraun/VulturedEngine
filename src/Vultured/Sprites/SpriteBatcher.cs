using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>One sprite piece as the GPU reads it: 96 bytes, the instance layout of sprite.vert and of the web sprite pass.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SpriteInstance
{
    /// <summary>World position of the corner at the start of both axes; W is the normal map strength.</summary>
    public Vector4 Origin;
    /// <summary>World vector along the width; W is the repetitions along it.</summary>
    public Vector4 AxisX;
    /// <summary>World vector along the height; W is the repetitions along it.</summary>
    public Vector4 AxisY;
    /// <summary>Texture coordinates at the left, bottom, right and top.</summary>
    public Vector4 Uv;
    /// <summary>Smallest and largest texture coordinates the piece samples.</summary>
    public Vector4 Clamp;
    public Vector4 Color;
}

/// <summary>Consecutive instances drawn with one call. A null texture is white, a null normal map is flat.</summary>
internal readonly record struct SpriteBatch(Texture? Texture, Texture? Normal, bool Lit, int First, int Count);

/// <summary>
/// Culls, sorts and packs a view's sprites, for the desktop <c>SpriteRenderer</c> and the web player alike. Sprites draw by
/// sorting layer, then order in layer, then depth or height, then tree order; each run that shares textures and lighting
/// becomes one instanced draw.
/// </summary>
internal sealed class SpriteBatcher
{
    private Vector2? _parallaxEye;
    private float _pixelGrid;
    private readonly List<SpriteBatch> _batches = [];
    private SpriteInstance[] _instances = [];
    private ulong[] _keys = [];
    private int[] _order = [];

    public ReadOnlySpan<SpriteInstance> Instances => _instances.AsSpan(0, InstanceCount);
    public int InstanceCount { get; private set; }
    public IReadOnlyList<SpriteBatch> Batches => _batches;

    /// <summary>Packs the sprites the view sees and returns how many there are.</summary>
    public int Prepare(Camera camera, in Matrix4x4 viewProjection, ReadOnlySpan<SpriteItem> items, uint layerMask, SpriteSortMode sort)
    {
        InstanceCount = 0;
        _batches.Clear();
        if (items.IsEmpty) return 0;
        Grow(ref _keys, items.Length);
        Grow(ref _order, items.Length);
        var frustum = new Frustum(viewProjection);
        var (eye, forward) = (camera.Eye, camera.Forward);
        _parallaxEye = camera.IgnoresParallax ? null : new(eye.X, eye.Y);
        _pixelGrid = camera.PixelGrid;
        var (count, pieces) = (0, 0);
        for (var index = 0; index < items.Length; index++)
        {
            ref readonly var item = ref items[index];
            if ((item.LayerMask & layerMask) == 0 || item.Settings.Tint.W <= 0 || !frustum.Intersects(Shifted(Bounds(item), Shift(item.Settings)))) continue;
            _keys[count] = SortKey(item, eye, forward, sort);
            _order[count++] = index;
            pieces += item.Sprite.Quads.Length;
        }
        Array.Sort(_keys, _order, 0, count);
        // The sort is not stable: sprites with equal keys go back to tree order.
        for (var start = 0; start < count;)
        {
            var end = start + 1;
            while (end < count && _keys[end] == _keys[start]) end++;
            if (end - start > 1) Array.Sort(_order, start, end - start);
            start = end;
        }

        Grow(ref _instances, pieces);
        for (var k = 0; k < count; k++) Add(items[_order[k]]);
        return count;
    }

    /// <summary>Smaller keys draw first: 8 bits of sorting layer, 16 of order in layer and 32 of distance or height.</summary>
    internal static ulong SortKey(in SpriteItem item, Vector3 eye, Vector3 forward, SpriteSortMode sort)
    {
        var position = item.World.Translation;
        var distance = sort == SpriteSortMode.Y ? position.Y : Vector3.Dot(position - eye, forward);
        // Flips the float's bits so that unsigned order is numeric order, then reverses it: farthest or highest first.
        var bits = BitConverter.SingleToUInt32Bits(distance + 0f);
        bits = ~((bits & 0x80000000) != 0 ? ~bits : bits | 0x80000000);
        return (ulong)(uint)item.Layer << 48 | (ulong)(ushort)(item.Settings.OrderInLayer - short.MinValue) << 32 | bits;
    }

    internal static BoundingSphere Bounds(in SpriteItem item)
    {
        var (min, size) = (item.Sprite.Min, item.Sprite.Size);
        return new BoundingSphere(new(min + size / 2, 0), size.Length() / 2).Transform(item.World);
    }

    /// <summary>What parallax adds to a sprite's position for the camera of the view.</summary>
    private Vector3 Shift(SpriteSettings settings) =>
        _parallaxEye is { } eye && settings.Parallax != Vector2.One ? new(eye * (Vector2.One - settings.Parallax), 0) : default;

    private static BoundingSphere Shifted(BoundingSphere bounds, Vector3 shift) => bounds with { Center = bounds.Center + shift };

    private void Add(in SpriteItem item)
    {
        var (sprite, settings, world) = (item.Sprite, item.Settings, item.World);
        var x = new Vector3(world.M11, world.M12, world.M13) * (settings.FlipX ? -1 : 1);
        var y = new Vector3(world.M21, world.M22, world.M23) * (settings.FlipY ? -1 : 1);
        var first = InstanceCount;
        var at = world.Translation + Shift(settings);
        if (_pixelGrid > 0 && sprite.Quads.Length > 0 && x.Y == 0 && y.X == 0)
        {
            // An upright sprite starts on a whole pixel of the grid. A turned one has no edges to put there.
            var corner = at + x * sprite.Quads[0].Min.X + y * sprite.Quads[0].Min.Y;
            at += new Vector3(MathF.Round(corner.X * _pixelGrid) / _pixelGrid - corner.X, MathF.Round(corner.Y * _pixelGrid) / _pixelGrid - corner.Y, 0);
        }
        foreach (ref readonly var quad in sprite.Quads)
            _instances[InstanceCount++] = new()
            {
                Origin = new(at + x * quad.Min.X + y * quad.Min.Y, settings.NormalStrength),
                AxisX = new(x * quad.Size.X, quad.Repeat.X),
                AxisY = new(y * quad.Size.Y, quad.Repeat.Y),
                Uv = quad.Uv,
                Clamp = quad.Clamp,
                Color = settings.Tint,
            };
        var batch = new SpriteBatch(sprite.DrawnTexture, sprite.DrawnNormal, settings.Lit, first, InstanceCount - first);
        if (_batches.Count > 0 && _batches[^1] is var last && last with { First = 0, Count = 0 } == batch with { First = 0, Count = 0 })
            _batches[^1] = last with { Count = InstanceCount - last.First };
        else _batches.Add(batch);
    }

    private static void Grow<T>(ref T[] array, int length)
    {
        if (array.Length < length) Array.Resize(ref array, Math.Max(length, Math.Max(256, array.Length * 2)));
    }
}
