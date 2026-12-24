using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>One sprite piece as the GPU reads it: 112 bytes, the instance layout of sprite.vert and of the web sprite pass.</summary>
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
    /// <summary>The light the sprite gives off; W is its <see cref="SpriteBatcher.Code"/>.</summary>
    public Vector4 Glow;
}

/// <summary>Consecutive instances drawn with one call. A null texture is white, a null normal map is flat.</summary>
/// <param name="Emission">What the emission multiplies; null, for white, when no sprite of the batch has any.</param>
/// <param name="Chunk">The tilemap chunk whose own instances are drawn, or null for the view's.</param>
/// <param name="Space">Index of the space of the instances in <see cref="SpriteBatcher.Spaces"/>.</param>
internal readonly record struct SpriteBatch(Texture? Texture, Texture? Normal, bool Lit, int First, int Count, TileChunkMesh? Chunk = null, int Space = 0,
    Texture? Emission = null, SpriteBlend Blend = SpriteBlend.Alpha);

/// <summary>
/// Culls, sorts and packs a view's sprites and tilemaps, for the desktop <c>SpriteRenderer</c> and the web player alike. Sprites draw by
/// sorting layer, then order in layer, then depth or height, then tree order; each run that shares textures and lighting
/// becomes one instanced draw. A tilemap layer comes before the sprites of its sorting layer and order, and each of its
/// chunks in view is one draw, with one more for each animated tile in it.
/// </summary>
internal sealed class SpriteBatcher
{
    /// <summary>What the code of an additive sprite has on top of its layer's.</summary>
    private const int Additive = 4096;

    private int[] _layerCodes = [];
    private int _layerCodeCount;
    private Vector2? _parallaxEye;
    private float _pixelGrid;
    private readonly List<SpriteBatch> _batches = [];
    private readonly List<SpriteSpace> _spaces = [];
    private SpriteInstance[] _instances = [];
    private ulong[] _keys = [];
    private int[] _order = [];

    public ReadOnlySpan<SpriteInstance> Instances => _instances.AsSpan(0, InstanceCount);
    public int InstanceCount { get; private set; }
    public IReadOnlyList<SpriteBatch> Batches => _batches;
    /// <summary>Where the instances of the batches are; the first is the world itself, which the sprites use.</summary>
    public IReadOnlyList<SpriteSpace> Spaces => _spaces;
    /// <summary>Tilemap chunks in view.</summary>
    public int ChunkCount { get; private set; }

    /// <summary>Packs the sprites the view sees and returns how many there are.</summary>
    public int Prepare(Camera camera, in Matrix4x4 viewProjection, ReadOnlySpan<SpriteItem> items, uint layerMask, SpriteSortMode sort) =>
        Prepare(camera, viewProjection, items, [], layerMask, sort);

    /// <summary>Packs the sprites and the tilemap chunks the view sees and returns how many sprites there are.</summary>
    public int Prepare(Camera camera, in Matrix4x4 viewProjection, ReadOnlySpan<SpriteItem> items, ReadOnlySpan<TilemapItem> maps, uint layerMask,
        SpriteSortMode sort, ReadOnlySpan<int> layerCodes = default)
    {
        Grow(ref _layerCodes, _layerCodeCount = layerCodes.Length);
        layerCodes.CopyTo(_layerCodes);
        InstanceCount = ChunkCount = 0;
        _batches.Clear();
        _spaces.Clear();
        _spaces.Add(SpriteSpace.Identity);
        if (items.IsEmpty && maps.IsEmpty) return 0;
        Grow(ref _keys, items.Length + maps.Length);
        Grow(ref _order, items.Length + maps.Length);
        var frustum = new Frustum(viewProjection);
        var (eye, forward) = (camera.Eye, camera.Forward);
        _parallaxEye = camera.IgnoresParallax ? null : new(eye.X, eye.Y);
        _pixelGrid = camera.PixelGrid;
        var count = 0;
        for (var index = 0; index < items.Length; index++)
        {
            ref readonly var item = ref items[index];
            if ((item.LayerMask & layerMask) == 0 || item.Settings.Tint.W <= 0 || !frustum.Intersects(Shifted(Bounds(item), Shift(item.Settings)))) continue;
            _keys[count] = SortKey(item, eye, forward, sort);
            _order[count++] = index;
        }
        var sprites = count;
        for (var index = 0; index < maps.Length; index++)
        {
            ref readonly var map = ref maps[index];
            if ((map.LayerMask & layerMask) == 0) continue;
            _keys[count] = SortKey(map.Layer, map.Settings.OrderInLayer);
            // Below every sprite's index, still in tree order.
            _order[count++] = index - maps.Length;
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

        for (var k = 0; k < count; k++)
            if (_order[k] < 0) Add(maps[_order[k] + maps.Length], frustum);
            else Add(items[_order[k]]);
        return sprites;
    }

    /// <summary>
    /// What the lit shader has to know about a sprite: which 2D lights and shadows its sorting layer takes, as
    /// <see cref="Light2DPacker.LayerCodes"/> has it, and whether it is additive.
    /// </summary>
    private float Code(int layer, SpriteBlend blend = SpriteBlend.Alpha) =>
        (layer < _layerCodeCount ? _layerCodes[layer] : 0) + (blend == SpriteBlend.Additive ? Additive : 0);

    /// <summary>Smaller keys draw first: 8 bits of sorting layer, 16 of order in layer and 32 of distance or height.</summary>
    internal static ulong SortKey(in SpriteItem item, Vector3 eye, Vector3 forward, SpriteSortMode sort) =>
        SortKey(item.Layer, item.Settings.OrderInLayer, item.World.Translation, eye, forward, sort);

    internal static ulong SortKey(int layer, short order, Vector3 position, Vector3 eye, Vector3 forward, SpriteSortMode sort)
    {
        var distance = sort == SpriteSortMode.Y ? position.Y : Vector3.Dot(position - eye, forward);
        // Flips the float's bits so that unsigned order is numeric order, then reverses it: farthest or highest first.
        var bits = BitConverter.SingleToUInt32Bits(distance + 0f);
        bits = ~((bits & 0x80000000) != 0 ? ~bits : bits | 0x80000000);
        return SortKey(layer, order) | bits;
    }

    /// <summary>The key of a tilemap layer, before every sprite with the same layer and order.</summary>
    internal static ulong SortKey(int layer, short order) => (ulong)(uint)layer << 48 | (ulong)(ushort)(order - short.MinValue) << 32;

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
        Grow(ref _instances, first + sprite.Quads.Length);
        var at = world.Translation + Shift(settings);
        // An upright sprite starts on a whole pixel of the grid. A turned one has no edges to put there.
        if (sprite.Quads.Length > 0 && x.Y == 0 && y.X == 0) at += Snap(at + x * sprite.Quads[0].Min.X + y * sprite.Quads[0].Min.Y);
        var glow = new Vector4(settings.Emission, Code(item.Layer, settings.Blend));
        foreach (ref readonly var quad in sprite.Quads)
            _instances[InstanceCount++] = new()
            {
                Origin = new(at + x * quad.Min.X + y * quad.Min.Y, settings.NormalStrength),
                AxisX = new(x * quad.Size.X, quad.Repeat.X),
                AxisY = new(y * quad.Size.Y, quad.Repeat.Y),
                Uv = quad.Uv,
                Clamp = quad.Clamp,
                Color = settings.Tint,
                Glow = glow,
            };
        AddBatch(new(sprite.DrawnTexture, sprite.DrawnNormal, settings.Lit, first, InstanceCount - first, Emission: sprite.DrawnEmission, Blend: settings.Blend));
    }

    /// <summary>How far a corner is from the pixel grid of a pixel-perfect camera.</summary>
    private Vector3 Snap(Vector3 corner) => _pixelGrid <= 0 ? default
        : new(MathF.Round(corner.X * _pixelGrid) / _pixelGrid - corner.X, MathF.Round(corner.Y * _pixelGrid) / _pixelGrid - corner.Y, 0);

    private void Add(in TilemapItem item, in Frustum frustum)
    {
        var (map, settings, mesh) = (item.Map, item.Settings, item.Mesh);
        var normal = settings.Lit ? map.DrawnNormal : null;
        var space = _spaces.Count;
        var world = item.World;
        if (world is { M12: 0, M21: 0 }) world.Translation += Snap(world.Translation);
        _spaces.Add(new(world, settings.Tint, settings.NormalStrength, Code(item.Layer)));
        foreach (var at in mesh.Chunks)
        {
            if (!frustum.Intersects(mesh.Bounds(at).Transform(item.World))) continue;
            ChunkCount++;
            var chunk = mesh.Mesh(at);
            if (chunk.StaticCount > 0) Draw(chunk, 0, chunk.StaticCount);
            foreach (var animation in chunk.Animations) Draw(chunk, animation.FirstAt(map.Seconds), animation.Count);
        }

        void Draw(TileChunkMesh chunk, int first, int count) => _batches.Add(new(map.DrawnTexture, normal, settings.Lit, first, count, chunk, space));
    }

    private void AddBatch(in SpriteBatch batch)
    {
        // A sprite without emission multiplies the map of its neighbours by zero.
        if (_batches.Count > 0 && _batches[^1] is { Chunk: null } last
            && (last.Emission is null || batch.Emission is null || ReferenceEquals(last.Emission, batch.Emission))
            && last with { First = 0, Count = 0, Emission = null } == batch with { First = 0, Count = 0, Emission = null })
            _batches[^1] = last with { Count = InstanceCount - last.First, Emission = last.Emission ?? batch.Emission };
        else _batches.Add(batch);
    }

    private static void Grow<T>(ref T[] array, int length)
    {
        if (array.Length < length) Array.Resize(ref array, Math.Max(length, Math.Max(256, array.Length * 2)));
    }
}
