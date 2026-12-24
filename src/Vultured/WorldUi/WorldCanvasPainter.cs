using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Draws the World canvases that changed into their textures, before the frame's scene passes, with the font atlas of the screen's canvas.</summary>
internal sealed unsafe class WorldCanvasPainter : IWorldCanvasPainter, IDisposable
{
    private readonly GraphicsDevice _gd;
    private readonly Renderer _renderer;
    private readonly Canvas2D _canvas;
    private readonly Pipeline _draw, _straighten;
    private readonly List<WorldCanvas> _pending = [];
    private readonly Dictionary<Texture, DescriptorSet> _sets = [];
    private readonly Slot[] _slots;
    private int _queued;

    /// <summary>What the commands of one frame in flight read.</summary>
    private struct Slot
    {
        public GpuBuffer? Vertices;
        public DescriptorPool Pool;
        public int PoolSize;
    }

    public WorldCanvasPainter(GraphicsDevice gd, Renderer renderer, Canvas2D canvas, int framesInFlight)
    {
        (_gd, _renderer, _canvas) = (gd, renderer, canvas);
        _slots = new Slot[framesInFlight];
        _draw = PipelineFactory.Create(gd, canvas.PipelineLayout, new PipelineOptions(
            "canvas.vert", "canvas.frag", VertexInput.ImGui, Format.R8G8B8A8Srgb, Blend: BlendMode.Alpha), "World canvas");
        _straighten = PipelineFactory.Create(gd, canvas.PipelineLayout, new PipelineOptions(
            "fullscreen.vert", "canvas_straight.frag", VertexInput.None, Format.R8G8B8A8Srgb), "World canvas alpha");
    }

    public void Paint(WorldCanvas canvas)
    {
        canvas.Prepare((width, height) =>
        {
            var texture = new CanvasTexture(_gd, width, height);
            return (texture, _renderer.CreateMaterial(texture, emissive: texture));
        });
        // Images made without a device queue their upload here, ahead of the picture that shows them.
        foreach (var batch in canvas.Geometry.Batches) batch.Image?.CanBind(_gd);
        // Each canvas queues the drawing again, and only the last one draws: after the uploads for all of them.
        _queued++;
        _gd.QueueTextureUpdate(Record);
        if (!_pending.Contains(canvas)) _pending.Add(canvas);
    }

    private void Record(CommandBuffer cmd, int frameIndex)
    {
        if (--_queued > 0) return;
        _pending.RemoveAll(static canvas => canvas.Texture is null);
        if (_pending.Count == 0) return;
        ref var slot = ref _slots[frameIndex];
        Prepare(ref slot);
        var vk = _gd.Vk;
        var vertexBuffer = slot.Vertices!.Handle;
        ulong offset = 0;
        vk.CmdBindVertexBuffers(cmd, 0, 1, in vertexBuffer, in offset);
        var first = 0;
        foreach (var canvas in _pending)
        {
            var (texture, geometry) = (canvas.Texture!, canvas.Geometry);
            var translucent = canvas.IsTranslucent;
            var target = translucent ? texture.WithScratch() : texture;
            target.Begin(cmd, Clear(canvas.Settings.Background));
            vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _draw);
            var transform = new Vector4(2 * geometry.Scale / texture.Width, 2 * geometry.Scale / texture.Height, -1, -1);
            vk.CmdPushConstants(cmd, _canvas.PipelineLayout, ShaderStageFlags.VertexBit, 0, (uint)sizeof(Vector4), &transform);
            foreach (var batch in geometry.Batches)
            {
                // There is no scene behind a canvas in the world to blur.
                if (batch.VertexCount == 0 || batch.Backdrop || batch.Image?.CanBind(_gd) == false) continue;
                var (x, y, width, height) = geometry.Scissor(batch, texture.Width, texture.Height);
                if (width == 0 || height == 0) continue;
                var scissor = new Rect2D(new Offset2D(x, y), new Extent2D((uint)width, (uint)height));
                vk.CmdSetScissor(cmd, 0, 1, in scissor);
                Bind(cmd, slot.Pool, batch.Image ?? _canvas.Atlas);
                vk.CmdDraw(cmd, (uint)batch.VertexCount, 1, (uint)(first + batch.FirstVertex), 0);
            }
            target.End(cmd);
            first += geometry.VertexSpan.Length;
            if (!translucent) continue;
            texture.Begin(cmd, Vector4.Zero);
            vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _straighten);
            Bind(cmd, slot.Pool, target);
            vk.CmdDraw(cmd, 3, 1, 0, 0);
            texture.End(cmd);
        }
        _pending.Clear();
        _sets.Clear();
    }

    /// <summary>Uploads the triangles of the pending canvases and makes room for the sets of their images.</summary>
    private void Prepare(ref Slot slot)
    {
        var vertices = 0;
        var sets = 1;
        foreach (var canvas in _pending)
        {
            vertices += canvas.Geometry.VertexSpan.Length;
            sets += 1 + canvas.Geometry.Batches.Count(static batch => batch.Image is not null);
        }
        var bytes = (ulong)(Math.Max(vertices, 1) * sizeof(CanvasVertex));
        if (slot.Vertices is null || slot.Vertices.Size < bytes)
        {
            // Safe to replace, as the pool below: the frame that used them has finished.
            slot.Vertices?.Dispose();
            slot.Vertices = new GpuBuffer(_gd, Math.Max(bytes * 2, 64 * 1024), BufferUsageFlags.VertexBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "World canvas vertices");
        }
        var target = new Span<CanvasVertex>(slot.Vertices.Map(), vertices);
        foreach (var canvas in _pending)
        {
            canvas.Geometry.VertexSpan.CopyTo(target);
            target = target[canvas.Geometry.VertexSpan.Length..];
        }

        if (slot.PoolSize >= sets)
        {
            _gd.Vk.ResetDescriptorPool(_gd.Device, slot.Pool, 0).ThrowOnError("vkResetDescriptorPool");
            return;
        }
        if (slot.PoolSize > 0) _gd.Vk.DestroyDescriptorPool(_gd.Device, slot.Pool, null);
        slot.PoolSize = Math.Max(32, sets * 2);
        var size = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, (uint)slot.PoolSize);
        var info = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = (uint)slot.PoolSize,
            PoolSizeCount = 1,
            PPoolSizes = &size,
        };
        _gd.Vk.CreateDescriptorPool(_gd.Device, in info, null, out slot.Pool).ThrowOnError("vkCreateDescriptorPool");
    }

    private void Bind(CommandBuffer cmd, DescriptorPool pool, Texture texture)
    {
        if (!_sets.TryGetValue(texture, out var set))
        {
            _sets[texture] = set = _canvas.AllocateSet(pool);
            _canvas.WriteSet(set, texture);
        }
        _gd.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _canvas.PipelineLayout, 0, 1, in set, 0, null);
    }

    private static Vector4 Clear(Vector4 srgb)
    {
        var alpha = Math.Clamp(srgb.W, 0, 1);
        // A trace of the background keeps its colour in the texels around the widgets, which filtering mixes in.
        var weight = alpha < 1 ? MathF.Max(alpha, 1 / 255f) : 1;
        return new Vector4(Linear(srgb.X) * weight, Linear(srgb.Y) * weight, Linear(srgb.Z) * weight, weight);

        static float Linear(float c) => c <= 0.04045f ? MathF.Max(c, 0) / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    public void Dispose()
    {
        var vk = _gd.Vk;
        foreach (var slot in _slots)
        {
            slot.Vertices?.Dispose();
            if (slot.PoolSize > 0) vk.DestroyDescriptorPool(_gd.Device, slot.Pool, null);
        }
        vk.DestroyPipeline(_gd.Device, _draw, null);
        vk.DestroyPipeline(_gd.Device, _straighten, null);
    }
}
