using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Draws <see cref="VolumetricFlame"/>s as proxy boxes whose fragment shader raymarches the fire.
/// The raymarch uses the scene's opaque depth to fade at intersections.
/// </summary>
internal sealed unsafe class FlameRenderer : IDisposable
{
    private const ShaderStageFlags AllStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;

    /// <summary>Layout of the push constant block in flame.vert and flame.frag; must fit the shared range.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        public Matrix4x4 ViewProjection;
        public Vector4 CameraTime; // xyz = camera position, w = seconds
        public Vector4 PositionRadius; // xyz = base centre, w = radius
        public Vector4 Params; // x = height, y = intensity, z = turbulence speed, w = temperature in kelvin
        public Vector4 SoftDepth; // x/y = camera near/far, z = softness distance
    }

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _pipeline;
    private readonly DebugPipelines _debug;
    private readonly PipelineOptions _options;
    private readonly List<Constants> _flames = [];

    public bool HasInstances => _flames.Count != 0;

    public FlameRenderer(GraphicsDevice gd, PipelineLayout layout, SampleCountFlags samples, DebugPipelines debug)
    {
        _gd = gd;
        _vk = gd.Vk;
        _layout = layout;
        _debug = debug;
        // Back faces are drawn so the camera can be inside the box; the shader writes the depth of
        // the ray's entry point, so the depth test hides the flame behind nearer geometry.
        _options = new PipelineOptions(
            "flame.vert", "flame.frag", VertexInput.None, RenderTarget.HdrFormat, samples,
            CompareOp.Less, DepthWrite: false, CullModeFlags.FrontBit, Blend: BlendMode.Additive);
        _pipeline = PipelineFactory.Create(gd, layout, _options);
    }

    public void Prepare(Camera camera, in Matrix4x4 viewProjection, ReadOnlySpan<VolumetricFlame> flames)
    {
        _flames.Clear();
        foreach (var flame in flames)
        {
            _flames.Add(new Constants
            {
                ViewProjection = viewProjection,
                CameraTime = new Vector4(camera.Position, flame.Time),
                PositionRadius = new Vector4(flame.Position, flame.Radius),
                Params = new Vector4(flame.Height, flame.Intensity * flame.Brightness, flame.TurbulenceSpeed, flame.Temperature),
                SoftDepth = new Vector4(camera.Near, camera.Far, flame.SoftnessDistance, 0),
            });
        }
    }

    public void Record(CommandBuffer cmd)
    {
        if (_flames.Count == 0) return;
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _debug.SelectEffect(_pipeline, _layout, _options));
        foreach (var flame in _flames)
        {
            var constants = flame;
            _vk.CmdPushConstants(cmd, _layout, AllStages, 0, (uint)sizeof(Constants), &constants);
            _vk.CmdDraw(cmd, 36, 1, 0, 0);
        }
    }

    public void Dispose() => _vk.DestroyPipeline(_gd.Device, _pipeline, null);
}
