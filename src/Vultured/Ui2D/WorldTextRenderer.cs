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

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct GlyphInstance(
        Vector4 Origin, Vector4 Across, Vector4 Down, Vector4 Uv,
        Vector4 Color, Vector4 OutlineColor, Vector4 ShadowColor, Vector4 Style);

    private readonly record struct Label(WorldText Text, WorldTextBasis Basis, float Depth);
    private readonly record struct Batch(DescriptorSet Set, uint First, uint Count, bool OnTop);

    private sealed class Atlas(Texture texture, Material material)
    {
        public Texture Texture { get; } = texture;
        public Material Material { get; } = material;
        public DescriptorSet Set => Material.DescriptorSet;
        public List<Label> DepthTested { get; } = [];
        public List<Label> OnTop { get; } = [];
    }

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _depthTested;
    private readonly Pipeline _onTop;
    private readonly Func<Texture, Material> _createMaterial;
    private readonly List<GpuBuffer?> _buffers = [];
    private readonly Dictionary<WorldTextFont, Atlas> _atlases = [];
    private readonly List<GlyphInstance> _glyphs = [];
    private readonly List<Batch> _batches = [];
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

    public int Prepare(int frame, Camera camera, in Matrix4x4 viewProjection, uint viewportHeight, Vector4 fog,
        ReadOnlySpan<WorldText> texts)
    {
        _frame = frame;
        while (_buffers.Count <= frame) _buffers.Add(null);
        _glyphs.Clear();
        _batches.Clear();
        _constants = new Constants
        {
            ViewProjection = viewProjection,
            CameraAndSpread = new Vector4(camera.Position, WorldTextFont.Spread),
            Fog = fog,
        };

        foreach (var text in texts)
        {
            if (!text.IsVisible() || text.Layout().Glyphs.Count == 0) continue;
            var world = text.Node.WorldMatrix;
            var basis = WorldTextBasis.Create(in world, camera, text.Orientation, text.Size, text.ScreenSize, viewportHeight);
            if (basis.Right == Vector3.Zero || basis.Down == Vector3.Zero) continue;

            var depth = Vector3.Dot(basis.Origin - camera.Position, camera.Forward);
            var atlas = AtlasFor(text.Font);
            (text.DrawOnTop ? atlas.OnTop : atlas.DepthTested).Add(new Label(text, basis, depth));
        }

        foreach (var atlas in _atlases.Values) AppendBatch(atlas.DepthTested, atlas.Set, onTop: false);
        foreach (var atlas in _atlases.Values) AppendBatch(atlas.OnTop, atlas.Set, onTop: true);
        if (_glyphs.Count > 0) Upload();
        return _batches.Count;
    }

    private Atlas AtlasFor(WorldTextFont font)
    {
        if (_atlases.TryGetValue(font, out var atlas)) return atlas;
        var texture = new Texture(_gd, WorldTextFont.AtlasWidth, font.AtlasHeight, font.Pixels,
            srgb: false, "World text SDF atlas", mipmapped: false);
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

    private void AppendBatch(List<Label> labels, DescriptorSet set, bool onTop)
    {
        if (labels.Count == 0) return;
        labels.Sort(static (a, b) => b.Depth.CompareTo(a.Depth));
        var first = _glyphs.Count;
        foreach (var (text, basis, _) in labels)
        {
            var block = text.Layout();
            var anchor = text.AnchorX(block.Width);
            const float maxEffect = 4;
            var shadow = Vector2.Clamp(text.ShadowOffset * WorldTextFont.RasterSize, new(-maxEffect), new(maxEffect));
            var outline = Math.Clamp(text.OutlineWidth * WorldTextFont.RasterSize, 0, maxEffect);
            var style = new Vector4(outline, shadow.X, shadow.Y, 0);
            foreach (var placed in block.Glyphs)
            {
                var glyph = text.Font.GetGlyph(placed.Character);
                if (glyph.Width == 0) continue;
                var origin = basis.At(placed.X - anchor + glyph.OffsetX / WorldTextFont.RasterSize,
                    placed.Y + glyph.OffsetY / WorldTextFont.RasterSize);
                _glyphs.Add(new GlyphInstance(new Vector4(origin, 0),
                    new Vector4(basis.Right * (glyph.Width / WorldTextFont.RasterSize), 0),
                    new Vector4(basis.Down * (glyph.Height / WorldTextFont.RasterSize), 0),
                    new Vector4(glyph.U0, glyph.V0, glyph.U1, glyph.V1), text.Color, text.OutlineColor, text.ShadowColor, style));
            }
        }
        labels.Clear();
        if (_glyphs.Count > first)
            _batches.Add(new Batch(set, (uint)first, (uint)(_glyphs.Count - first), onTop));
    }

    private void Upload()
    {
        var buffer = _buffers[_frame];
        var bytes = (ulong)_glyphs.Count * (uint)sizeof(GlyphInstance);
        if (buffer is null || buffer.Size < bytes)
        {
            var replacement = new GpuBuffer(_gd, Math.Max(bytes, (buffer?.Size ?? 4096) * 2),
                BufferUsageFlags.VertexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                $"World text instances {_frame}");
            buffer?.Dispose();
            _buffers[_frame] = buffer = replacement;
        }
        buffer.Write<GlyphInstance>(CollectionsMarshal.AsSpan(_glyphs));
    }

    public void Record(CommandBuffer cmd)
    {
        if (_batches.Count == 0) return;

        var buffer = _buffers[_frame]!.Handle;
        ulong offset = 0;
        _vk.CmdBindVertexBuffers(cmd, 0, 1, in buffer, in offset);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _depthTested);
        var constants = _constants;
        _vk.CmdPushConstants(cmd, _layout, Stages, 0, (uint)sizeof(Constants), &constants);
        var onTop = false;
        foreach (var batch in _batches)
        {
            if (batch.OnTop && !onTop)
            {
                onTop = true;
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _onTop);
            }
            var set = batch.Set;
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 1, 1, in set, 0, null);
            _vk.CmdDraw(cmd, 6, batch.Count, 0, batch.First);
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
        _batches.Clear();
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
