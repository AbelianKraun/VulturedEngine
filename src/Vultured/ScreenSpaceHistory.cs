using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// The per-frame constants of the screen-space AO and reflection passes (screen_space.glsl), and the history they
/// reproject: the previous view-projection and whether last frame's AO and reflections are valid. Shared by
/// <c>ScreenSpacePasses</c> and the web player.
/// </summary>
internal sealed class ScreenSpaceHistory
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Uniforms(
        Matrix4x4 Projection, Matrix4x4 InverseProjection, Matrix4x4 PreviousClipFromView,
        Vector4 Parameters, Vector4 Temporal, Vector4 ReflectionFade);

    private Matrix4x4 _previousViewProjection;
    private Matrix4x4 _previousProjection;
    private Vector4 _previousParameters;
    private bool _previousAo, _previousSsr;
    private uint _sequence;

    /// <summary>Discard history on resize, projection changes, settings changes or an explicit camera cut.</summary>
    internal void Reset()
    {
        _previousAo = _previousSsr = false;
        _sequence = 0;
    }

    /// <summary>Whether a new projection or new settings discard the history this frame.</summary>
    internal bool Changed(in Matrix4x4 projection, Vector4 parameters) =>
        projection != _previousProjection || parameters != _previousParameters;

    /// <summary>
    /// This frame's constants. <paramref name="projection"/> is the camera's Vulkan projection: its NDC Y runs down the
    /// screen like texture rows on both backends, so the passes read the same uv.
    /// </summary>
    internal Uniforms Next(in Matrix4x4 projection, in Matrix4x4 view, float near, bool ao, bool ssr, Vector4 parameters)
    {
        if (Changed(in projection, parameters)) Reset();
        Matrix4x4.Invert(projection, out var inverseProjection);
        Matrix4x4.Invert(view, out var inverseView);
        var values = new Uniforms(projection, inverseProjection, inverseView * _previousViewProjection, parameters,
            new Vector4(_previousAo ? 1f : 0f, _previousSsr ? 1f : 0f, _sequence++ % 24, near),
            new Vector4(ScreenSpaceMath.ReflectionEdgeWidth, ScreenSpaceMath.ReflectionFadeStart,
                ScreenSpaceMath.ReflectionFadeEnd, 0));
        _previousViewProjection = view * projection;
        _previousProjection = projection;
        _previousParameters = parameters;
        _previousAo = ao;
        _previousSsr = ssr;
        return values;
    }
}
