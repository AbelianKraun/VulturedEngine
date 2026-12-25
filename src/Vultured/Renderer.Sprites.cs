using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private SpriteRenderer _sprites = null!;
    private Light2DRenderer _lights2D = null!;
    private Func<Texture, int> _imageLayer2D = null!;

    /// <summary>The sprites of the next frame, which <see cref="Application"/> collects from its scenes.</summary>
    internal List<SpriteItem> Sprites { get; } = [];
    /// <summary>The tilemap layers of the next frame, collected with the sprites.</summary>
    internal List<TilemapItem> Tilemaps { get; } = [];

    /// <summary>The 2D lights and shadow casters of the next frame, collected with the sprites.</summary>
    internal Lights2DFrame Lights2D { get; } = new();

    private void CreateSprites()
    {
        var skins = new SpriteSkinBuffers(_gd);
        _lights2D = new Light2DRenderer(_gd, _frameLayout, _materialLayout, skins.SetLayout, new PushConstantRange(AllStages, 0, EffectPushBytes));
        _imageLayer2D = _lightImages.ImageLayer;
        _sprites = new SpriteRenderer(_gd, _lights2D, skins, _samples, _debug, _whiteTexture, _flatNormalMap,
            () => AllocateSet(_materialLayout), ReleaseSet, (set, binding, texture) => WriteImage(set, binding, texture.Sampler, texture.View));
    }

    /// <summary>Packs the view's sprites and adds them to <see cref="Stats"/>. Call it after the view's meshes are classified.</summary>
    private readonly List<SpriteItem> _shownSprites = [];
    private readonly List<TilemapItem> _shownTilemaps = [];

    private void PrepareSprites(int slot, Camera camera, in Matrix4x4 viewProjection, uint layerMask, DebugView debugView = DebugView.Lit,
        IReadOnlySet<int>? hidden = null)
    {
        var (sprites, maps) = (Sprites, Tilemaps);
        if (hidden is { Count: > 0 })
        {
            (sprites, maps) = (_shownSprites, _shownTilemaps);
            sprites.Clear();
            maps.Clear();
            foreach (ref readonly var item in CollectionsMarshal.AsSpan(Sprites))
                if (!hidden.Contains(item.Layer)) sprites.Add(item);
            foreach (ref readonly var map in CollectionsMarshal.AsSpan(Tilemaps))
                if (!hidden.Contains(map.Layer)) maps.Add(map);
        }
        // The debug views draw unlit sprites with the lit shader too, which reads the lights.
        if (HasLitSprites() || debugView != DebugView.Lit && Sprites.Count + Tilemaps.Count > 0) _lights2D.Prepare(slot, camera, in viewProjection, Lights2D, layerMask, _settings.SpriteLighting, _imageLayer2D, Tier.Light2DSamples);
        else _lights2D.Clear();
        var (drawn, chunks, draws) = _sprites.Prepare(slot, camera, in viewProjection, CollectionsMarshal.AsSpan(sprites),
            CollectionsMarshal.AsSpan(maps), layerMask, _settings.SpriteSort, _lights2D.LayerCodes);
        Stats = Stats with { Sprites = drawn, TileChunks = chunks, SpriteDraws = draws, DrawCalls = Stats.DrawCalls + draws,
            Lights2D = _lights2D.LightCount, ShadowEdges2D = _lights2D.EdgeCount };
    }

    private bool HasLitSprites()
    {
        foreach (ref readonly var item in CollectionsMarshal.AsSpan(Sprites))
            if (item.Settings.Lit) return true;
        foreach (ref readonly var map in CollectionsMarshal.AsSpan(Tilemaps))
            if (map.Settings.Lit) return true;
        return false;
    }

    private void RecordSprites(CommandBuffer cmd)
    {
        if (Stats.SpriteDraws == 0) return;
        var scope = _profiler.Begin(cmd, "Sprites");
        _sprites.Record(cmd);
        _profiler.End(cmd, scope);
    }
}
