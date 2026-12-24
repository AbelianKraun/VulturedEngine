using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

internal sealed unsafe class WorldTextRenderer : IDisposable
{
    private const ShaderStageFlags Stages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;

    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        public Matrix4x4 ViewProjection;
        public Vector4 CameraAndSpread;
        public Vector4 Fog;
    }

    private sealed class Atlas(Texture texture, Material material)
    {
        public Texture Texture { get; } = texture;
        public Material Material { get; } = material;
        public DescriptorSet Set => Material.DescriptorSet;
    }

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _depthTested;
    private readonly Pipeline _onTop;
    private readonly Func<Texture, Material> _createMaterial;
    private readonly List<GpuBuffer?> _buffers = [];
    private readonly Dictionary<WorldTextFont, Atlas> _atlases = [];
    private readonly Dictionary<Texture, Material> _pages = [];
    private readonly HashSet<WorldTextFont> _fonts = [];
    private readonly HashSet<WorldTextFont> _begun = [];
    private readonly WorldTextBatcher _batcher = new();
    private Constants _constants;
    private int _frame;

    public WorldTextRenderer(GraphicsDevice gd, PipelineLayout layout, SampleCountFlags samples,
        Func<Texture, Material> createMaterial)
    {
        _gd = gd;
        _vk = gd.Vk;
        _layout = layout;
        _createMaterial = createMaterial;
        var options = new PipelineOptions("world_text.vert", "world_text.frag", VertexInput.WorldTextInstance,
            RenderTarget.HdrFormat, samples, CompareOp.LessOrEqual, Blend: BlendMode.Alpha);
        _depthTested = PipelineFactory.Create(gd, layout, options, "World text depth-tested");
        _onTop = PipelineFactory.Create(gd, layout, options with { DepthCompare = CompareOp.Always }, "World text on top");
    }

    /// <summary>Makes the characters this frame shows for the first time, before anything is recorded.</summary>
    public void AddGlyphs(ReadOnlySpan<WorldText> texts)
    {
        WorldTextBatcher.AddGlyphs(texts, _begun, page => page.CanBind(_gd));
        _fonts.UnionWith(_begun);
    }

    public int Prepare(int frame, Camera camera, in Matrix4x4 viewProjection, uint viewportHeight, Vector4 fog,
        ReadOnlySpan<WorldText> texts)
    {
        _frame = frame;
        while (_buffers.Count <= frame) _buffers.Add(null);
        _constants = new Constants
        {
            ViewProjection = viewProjection,
            CameraAndSpread = new Vector4(camera.Position, WorldTextFont.Spread),
            Fog = fog,
        };

        _batcher.Prepare(camera, viewportHeight, texts);
        // A page belongs to the first device that draws it.
        _batcher.Batches.RemoveAll(batch => batch.Page?.CanBind(_gd) == false);
        foreach (var batch in _batcher.Batches)
            if (batch.Page is not { } page) AtlasFor(batch.Font);
            else if (!_pages.ContainsKey(page)) _pages.Add(page, _createMaterial(page));
        if (_batcher.Glyphs.Count > 0) Upload();
        return _batcher.Batches.Count;
    }

    private Atlas AtlasFor(WorldTextFont font)
    {
        if (_atlases.TryGetValue(font, out var atlas)) return atlas;
        var texture = new Texture(_gd, WorldTextFont.AtlasWidth, font.AtlasHeight, font.Pixels,
            srgb: false, "World text SDF atlas", new TextureSampling(Mipmaps: false));
        try
        {
            atlas = new Atlas(texture, _createMaterial(texture));
            _atlases.Add(font, atlas);
            return atlas;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    private void Upload()
    {
        var buffer = _buffers[_frame];
        var bytes = (ulong)_batcher.Glyphs.Count * (uint)sizeof(WorldTextBatcher.GlyphInstance);
        if (buffer is null || buffer.Size < bytes)
        {
            var replacement = new GpuBuffer(_gd, Math.Max(bytes, (buffer?.Size ?? 4096) * 2),
                BufferUsageFlags.VertexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                $"World text instances {_frame}");
            buffer?.Dispose();
            _buffers[_frame] = buffer = replacement;
        }
        buffer.Write<WorldTextBatcher.GlyphInstance>(CollectionsMarshal.AsSpan(_batcher.Glyphs));
    }

    public void Record(CommandBuffer cmd)
    {
        if (_batcher.Batches.Count == 0) return;

        var buffer = _buffers[_frame]!.Handle;
        ulong offset = 0;
        _vk.CmdBindVertexBuffers(cmd, 0, 1, in buffer, in offset);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _depthTested);
        var constants = _constants;
        _vk.CmdPushConstants(cmd, _layout, Stages, 0, (uint)sizeof(Constants), &constants);
        var onTop = false;
        foreach (var batch in _batcher.Batches)
        {
            if (batch.OnTop && !onTop)
            {
                onTop = true;
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _onTop);
            }
            var set = batch.Page is { } page ? _pages[page].DescriptorSet : _atlases[batch.Font].Set;
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 1, 1, in set, 0, null);
            _vk.CmdDraw(cmd, 6, (uint)batch.Count, 0, (uint)batch.First);
        }
    }

    internal void Clear()
    {
        foreach (var buffer in _buffers) buffer?.Dispose();
        _buffers.Clear();
        foreach (var atlas in _atlases.Values)
        {
            atlas.Material.Dispose();
            atlas.Texture.Dispose();
        }
        _atlases.Clear();
        foreach (var material in _pages.Values) material.Dispose();
        _pages.Clear();
        foreach (var font in _fonts) font.ReleaseGpu();
        _fonts.Clear();
        _batcher.Clear();
    }

    public void Dispose()
    {
        _gd.DeferDestroy(() =>
        {
            _vk.DestroyPipeline(_gd.Device, _onTop, null);
            _vk.DestroyPipeline(_gd.Device, _depthTested, null);
        });
        Clear();
        _atlases.Clear();
    }
}
