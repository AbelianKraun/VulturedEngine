using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Draws a view's sprites and tilemaps after its transparent meshes: one instanced call per run of sprites that share textures and per tilemap chunk.</summary>
internal sealed unsafe class SpriteRenderer(
    GraphicsDevice gd, PipelineLayout layout, SampleCountFlags samples, DebugPipelines debug, Texture white, Texture flatNormal,
    Func<DescriptorSet> allocateSet, Action<DescriptorSet> releaseSet, Action<DescriptorSet, uint, Texture> writeTexture) : IDisposable
{
    private sealed class Slot
    {
        public GpuBuffer? Buffer;
        public List<DescriptorSet> Sets { get; } = [];
    }

    private readonly List<Slot> _slots = [];
    private readonly SpriteBatcher _batcher = new();
    private readonly Dictionary<(Texture, Texture), DescriptorSet> _textures = [];
    private readonly PipelineOptions _litOptions = new("sprite.vert", "sprite_lit.frag", VertexInput.SpriteInstance, RenderTarget.HdrFormat,
        samples, CompareOp.LessOrEqual, Blend: BlendMode.Alpha, FragmentVariant: 2);
    private readonly TileChunkBuffers<GpuBuffer> _chunks = new(mesh => CreateChunk(gd, mesh), static buffer => buffer.Dispose());
    private Pipeline _unlit, _lit;
    private int _slotIndex;

    /// <summary>Packs the sprites and tilemap chunks a view sees. Returns how many there are and the draws they take.</summary>
    public (int Sprites, int Chunks, int Draws) Prepare(int slotIndex, Camera camera, in Matrix4x4 viewProjection, ReadOnlySpan<SpriteItem> items,
        ReadOnlySpan<TilemapItem> maps, uint layerMask, SpriteSortMode sort)
    {
        _textures.Clear();
        _chunks.Sweep();
        var visible = _batcher.Prepare(camera, in viewProjection, items, maps, layerMask, sort);
        if (_batcher.Batches.Count == 0) return default;

        _slotIndex = slotIndex;
        while (_slots.Count <= slotIndex) _slots.Add(new Slot());
        var slot = _slots[slotIndex];
        var bytes = (ulong)_batcher.InstanceCount * (uint)sizeof(SpriteInstance);
        if (slot.Buffer is null || slot.Buffer.Size < bytes)
        {
            var buffer = new GpuBuffer(gd, Math.Max(bytes, (slot.Buffer?.Size ?? 8192) * 2), BufferUsageFlags.VertexBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"Sprite instances slot {slotIndex}");
            slot.Buffer?.Dispose();
            slot.Buffer = buffer;
        }
        slot.Buffer.Write(_batcher.Instances);

        var (needsLit, needsUnlit) = (false, false);
        foreach (var batch in _batcher.Batches)
        {
            needsLit |= batch.Lit;
            needsUnlit |= !batch.Lit;
            var key = Textures(batch);
            if (_textures.ContainsKey(key)) continue;
            var index = _textures.Count;
            if (index == slot.Sets.Count)
            {
                var created = allocateSet();
                gd.SetName(created, $"Sprite textures {index} slot {slotIndex}");
                slot.Sets.Add(created);
            }
            var set = slot.Sets[index];
            writeTexture(set, 0, key.Color);
            writeTexture(set, 1, key.Normal);
            _textures.Add(key, set);
        }

        if (needsUnlit && _unlit.Handle == 0) _unlit = PipelineFactory.Create(gd, layout, _litOptions with { FragmentShader = "sprite.frag", FragmentVariant = null }, "Sprites");
        if (needsLit && _lit.Handle == 0) _lit = PipelineFactory.Create(gd, layout, _litOptions, "Lit sprites");
        return (visible, _batcher.ChunkCount, _batcher.Batches.Count);
    }

    public void Record(CommandBuffer cmd)
    {
        if (_batcher.Batches.Count == 0) return;
        var vk = gd.Vk;
        var stream = _slots[_slotIndex].Buffer!.Handle;
        ulong offset = 0;
        Silk.NET.Vulkan.Buffer boundBuffer = default;
        var boundSpace = -1;
        Pipeline boundPipeline = default;
        DescriptorSet boundSet = default;
        foreach (var batch in _batcher.Batches)
        {
            // The lit shader knows the debug views, and both read the same textures.
            var pipeline = debug.Select(batch.Lit ? _lit : _unlit, layout, _litOptions);
            if (pipeline.Handle != boundPipeline.Handle) vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, boundPipeline = pipeline);
            var set = _textures[Textures(batch)];
            if (set.Handle != boundSet.Handle)
            {
                vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, layout, 1, 1, in set, 0, null);
                boundSet = set;
            }
            var buffer = batch.Chunk is { } chunk ? _chunks.Get(chunk).Handle : stream;
            if (buffer.Handle != boundBuffer.Handle)
            {
                vk.CmdBindVertexBuffers(cmd, 0, 1, in buffer, in offset);
                boundBuffer = buffer;
            }
            if (batch.Space != boundSpace)
            {
                var space = _batcher.Spaces[boundSpace = batch.Space];
                vk.CmdPushConstants(cmd, layout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(SpriteSpace), &space);
            }
            vk.CmdDraw(cmd, 6, (uint)batch.Count, 0, (uint)batch.First);
        }
    }

    private static GpuBuffer CreateChunk(GraphicsDevice gd, TileChunkMesh mesh) =>
        GpuBuffer.CreateWithData<SpriteInstance>(gd, mesh.Tiles, BufferUsageFlags.VertexBufferBit, "Tilemap chunk");

    private (Texture Color, Texture Normal) Textures(in SpriteBatch batch) =>
        (batch.Texture is { } texture && texture.CanBind(gd) ? texture : white,
            batch.Normal is { } normal && normal.CanBind(gd) ? normal : flatNormal);

    public void ReleaseViewSlots() => ReleaseSlots(Renderer.FramesInFlight);

    private void ReleaseSlots(int keep)
    {
        for (var i = _slots.Count - 1; i >= keep; i--)
        {
            _slots[i].Buffer?.Dispose();
            foreach (var set in _slots[i].Sets) releaseSet(set);
            _slots.RemoveAt(i);
        }
    }

    public void Dispose()
    {
        ReleaseSlots(0);
        _chunks.Clear();
        gd.Vk.DestroyPipeline(gd.Device, _unlit, null);
        gd.Vk.DestroyPipeline(gd.Device, _lit, null);
    }
}
