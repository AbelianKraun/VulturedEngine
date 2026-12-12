using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

/// <summary>
/// Particles in the browser, as the desktop <c>ParticleRenderer</c> draws them: the emitters of every loaded scene go
/// through the shared <see cref="ParticleBatcher{TSprite}"/>, and the frame's instances reach WebGPU in one call, drawn
/// after rain and snow and before the world text. Each sprite is the soft default or a <see cref="Texture"/>, uploaded once
/// through <see cref="TextureId"/>; emitters that share one and a blend mode share a draw, as on desktop.
/// </summary>
internal sealed partial class WebGpuRenderer
{
    private static readonly ParticleBatcher<Texture> Particles = new(static emitter => emitter.DrawnTexture);
    private static readonly List<ParticleEmitter> FrameEmitters = [];
    private static int _softSprite;

    /// <summary>Packs the particles of every loaded scene seen from <paramref name="camera"/> and hands them to the frame. Returns how many are drawn.</summary>
    internal static int DrawParticles(PackedAssets assets, Camera camera, IEnumerable<Scene> scenes)
    {
        FrameEmitters.Clear();
        foreach (var scene in scenes) FrameEmitters.AddRange(scene.Emitters);
        var count = Particles.Prepare(camera.Position, CollectionsMarshal.AsSpan(FrameEmitters));
        FrameEmitters.Clear();
        if (count == 0) return 0;
        var batches = new int[Particles.Batches.Count * 4];
        for (var i = 0; i < Particles.Batches.Count; i++)
        {
            var (sprite, additive, first, length) = Particles.Batches[i];
            ((ReadOnlySpan<int>)[Sprite(assets, sprite), additive ? 1 : 0, first, length]).CopyTo(batches.AsSpan(i * 4));
        }
        var right = camera.Right;
        ReadOnlySpan<Vector4> axes = [new(right, 0), new(Vector3.Cross(right, camera.Forward), 0)];
        DrawParticleInstances(MemoryMarshal.AsBytes(Particles.Instances).ToArray(), MemoryMarshal.AsBytes(batches.AsSpan()).ToArray(),
            MemoryMarshal.AsBytes(axes).ToArray());
        return count;
    }

    /// <summary>The WebGPU texture of a sprite; null, and a texture missing from the package, use the soft default.</summary>
    private static int Sprite(PackedAssets assets, Texture? texture)
    {
        var id = texture is null ? 0 : TextureId(assets, texture);
        if (id != 0) return id;
        if (_softSprite == 0)
            _softSprite = AddTexture(ParticleBatcher<Texture>.SoftSpriteSize, ParticleBatcher<Texture>.SoftSpriteSize, false,
                ParticleBatcher<Texture>.SoftSprite());
        return _softSprite;
    }

    /// <summary>The session ends: the soft default sprite goes with it.</summary>
    internal static void ReleaseParticleSprites()
    {
        if (_softSprite != 0) ReleaseTexture(_softSprite);
        ForgetParticleSprites();
    }

    private static void ForgetParticleSprites() => _softSprite = 0;

    [JSImport("drawParticles", "vulturedWeb")]
    private static partial void DrawParticleInstances(byte[] instances, byte[] batches, byte[] axes);
}
