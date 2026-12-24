using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>The ground marks as the shaders read them: groundMarks, groundSnow and groundLayers in common.glsl (std140).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GroundMarkUniforms
{
    [InlineArray(4)]
    internal struct LayerArray { private Vector4 _first; }

    public Vector4 Marks;
    public Vector4 Snow;
    public LayerArray Layers;
}
