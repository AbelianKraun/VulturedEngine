using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using Vultured.Player;

namespace Vultured.Web;

/// <summary>
/// Particles in the browser, as the desktop <c>ParticleRenderer</c> draws them: the emitters of every loaded scene go
/// through the shared <see cref="ParticleBatcher{TSprite}"/>, and the frame's instances reach WebGPU in one call, drawn
/// after rain and snow and before the world text. Each sprite (the soft default or a component's texture) uploads once.
/// </summary>
internal sealed partial class WebGpuRenderer
{
    private static readonly ParticleBatcher<string> Particles = new(static emitter => emitter.TextureKey);
    private static readonly List<ParticleEmitter> FrameEmitters = [];
    /// <summary>The WebGPU texture of each particle sprite key; 0 marks a key missing from the package, drawn with the default.</summary>
    private static readonly Dictionary<string, int> ParticleSprites = new(StringComparer.Ordinal);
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

    /// <summary>The WebGPU texture of a sprite key, uploading it on first use; null and missing keys use the soft default.</summary>
    private static int Sprite(PackedAssets assets, string? key)
    {
        var id = 0;
        if (key is not null && !ParticleSprites.TryGetValue(key, out id))
        {
            using var stream = assets.OpenTexture(key, BuildAssetKind.Color);
            if (stream is null) Log.Warning($"A particle emitter draws the default sprite: its texture '{key}' is not in the game package.");
            ParticleSprites[key] = id = stream is null ? 0 : UploadCooked(CookedTexture.ReadData(stream), BuildAssetKind.Color);
        }
        if (id != 0) return id;
        if (_softSprite == 0)
            _softSprite = AddTexture(ParticleBatcher<string>.SoftSpriteSize, ParticleBatcher<string>.SoftSpriteSize, false,
                ParticleBatcher<string>.SoftSprite());
        return _softSprite;
    }

    /// <summary>The session ends: its particle sprites go with it.</summary>
    internal static void ReleaseParticleSprites()
    {
        foreach (var id in ParticleSprites.Values)
            if (id != 0) ReleaseTexture(id);
        if (_softSprite != 0) ReleaseTexture(_softSprite);
        ForgetParticleSprites();
    }

    private static void ForgetParticleSprites()
    {
        ParticleSprites.Clear();
        _softSprite = 0;
    }

    [JSImport("drawParticles", "vulturedWeb")]
    private static partial void DrawParticleInstances(byte[] instances, byte[] batches, byte[] axes);
}
