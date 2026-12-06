#if VULTURED_DISTRIBUTION
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>The debug overlay is unavailable in distribution builds.</summary>
public sealed class DebugUi : IDisposable
{
    private DebugUi() { }
    public bool WantsMouse => false;
    public bool WantsKeyboard => false;
    public bool WantsGamepad => false;
    internal void BeginFrame(float deltaSeconds) { }
    internal void EndFrame() { }
    internal void Record(CommandBuffer cmd, int frameIndex, Image image, ImageView target, Extent2D extent) { }
    public void Dispose() { }
}
#endif
