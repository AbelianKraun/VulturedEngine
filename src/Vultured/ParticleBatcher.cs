using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>One particle as the GPU reads it: 52 bytes, the instance layout of particle.vert and of the web particle pass.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ParticleInstance
{
    public Vector4 PositionSize;
    public Vector4 Color;
    public float Rotation;
    public float SoftnessDistance;
    /// <summary>From the tail of a velocity-stretched streak to its head, the particle, along the velocity; zero for a round quad.</summary>
    public Vector3 Stretch;
}

/// <summary>Consecutive instances drawn with one sprite and one blend mode. A null sprite is the soft round default.</summary>
internal readonly record struct ParticleBatch<TSprite>(TSprite? Sprite, bool Additive, int First, int Count) where TSprite : class;

/// <summary>
/// Packs a frame's particles for drawing, for the desktop <c>ParticleRenderer</c> and the web player alike. Alpha particles of all
/// emitters are merged and sorted back to front; additive ones add up in any order, so they follow in emitter order.
/// Consecutive instances that share a sprite and a blend mode form one batch, drawn with one instanced call.
/// </summary>
internal sealed class ParticleBatcher<TSprite> where TSprite : class
{
    /// <summary>Instances one frame can hold; the rest are dropped.</summary>
    public const int MaxInstances = 32768;

    /// <summary>Side of <see cref="SoftSprite"/> in pixels.</summary>
    public const int SoftSpriteSize = 64;

    private readonly Func<ParticleEmitter, TSprite?> _sprite;
    private readonly List<ParticleBatch<TSprite>> _batches = [];
    /// <summary>The distinct sprites of this frame; emitters refer to them by slot, so runs compare integers.</summary>
    private readonly List<TSprite?> _sprites = [];
    private int[] _emitterSlot = new int[16];
    private ParticleInstance[] _instances = new ParticleInstance[256];
    private ParticleInstance[] _alpha = new ParticleInstance[256];
    private int[] _alphaSlot = new int[256];
    private float[] _keys = new float[256];
    private int[] _order = new int[256];
    private int _count;

    /// <param name="sprite">The sprite an emitter draws with, null for the soft round default.</param>
    public ParticleBatcher(Func<ParticleEmitter, TSprite?> sprite) => _sprite = sprite;

    public ReadOnlySpan<ParticleInstance> Instances => _instances.AsSpan(0, _count);
    public IReadOnlyList<ParticleBatch<TSprite>> Batches => _batches;

    /// <summary>Packs every live particle of <paramref name="emitters"/> seen from <paramref name="eye"/>. Returns how many are drawn.</summary>
    public int Prepare(Vector3 eye, ReadOnlySpan<ParticleEmitter> emitters)
    {
        _count = 0;
        _batches.Clear();
        _sprites.Clear();
        Grow(ref _emitterSlot, emitters.Length);
        var alphaCount = 0;
        var additiveCount = 0;
        for (var e = 0; e < emitters.Length; e++)
        {
            var emitter = emitters[e];
            var particles = emitter.Particles;
            if (particles.IsEmpty) continue;
            var slot = _emitterSlot[e] = Slot(_sprite(emitter));
            if (emitter.Blend != ParticleBlend.Alpha)
            {
                additiveCount += particles.Length;
                continue;
            }
            var end = alphaCount + particles.Length;
            Grow(ref _alpha, end);
            Grow(ref _alphaSlot, end);
            Grow(ref _keys, end);
            Grow(ref _order, end);
            for (var i = 0; i < particles.Length; i++, alphaCount++)
            {
                ref readonly var particle = ref particles[i];
                _alpha[alphaCount] = ToInstance(in particle, emitter);
                _alphaSlot[alphaCount] = slot;
                _keys[alphaCount] = -Vector3.DistanceSquared(eye, particle.Position); // Farthest first.
                _order[alphaCount] = alphaCount;
            }
        }
        Array.Sort(_keys, _order, 0, alphaCount);

        Grow(ref _instances, Math.Min(MaxInstances, alphaCount + additiveCount));
        var alphaDrawn = Math.Min(alphaCount, MaxInstances);
        var runStart = 0;
        for (var k = 0; k < alphaDrawn; k++)
        {
            var source = _order[k];
            _instances[k] = _alpha[source];
            if (k > 0 && _alphaSlot[source] != _alphaSlot[_order[k - 1]])
            {
                AddBatch(_alphaSlot[_order[k - 1]], additive: false, runStart, k);
                runStart = k;
            }
        }
        if (alphaDrawn > 0) AddBatch(_alphaSlot[_order[alphaDrawn - 1]], additive: false, runStart, alphaDrawn);
        _count = alphaDrawn;

        for (var e = 0; e < emitters.Length && _count < MaxInstances; e++)
        {
            var emitter = emitters[e];
            var particles = emitter.Particles;
            if (emitter.Blend != ParticleBlend.Additive || particles.IsEmpty) continue;
            var start = _count;
            var length = Math.Min(particles.Length, MaxInstances - start);
            for (var i = 0; i < length; i++) _instances[start + i] = ToInstance(in particles[i], emitter);
            _count += length;
            AddBatch(_emitterSlot[e], additive: true, start, _count);
        }
        return _count;
    }

    /// <summary>
    /// RGBA8 pixels of the default sprite: a white disc whose alpha falls smoothly to zero at the edge, so overlapping
    /// quads show no seams. Sample it as linear (not sRGB).
    /// </summary>
    public static byte[] SoftSprite()
    {
        const int size = SoftSpriteSize;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var dx = (x + 0.5f) / size * 2 - 1;
            var dy = (y + 0.5f) / size * 2 - 1;
            var fall = Math.Clamp(1 - MathF.Sqrt(dx * dx + dy * dy), 0f, 1f);
            var alpha = fall * fall * (3 - 2 * fall); // smoothstep
            var i = (y * size + x) * 4;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = 255;
            pixels[i + 3] = (byte)(alpha * 255 + 0.5f);
        }
        return pixels;
    }

    private int Slot(TSprite? sprite)
    {
        for (var slot = 0; slot < _sprites.Count; slot++)
            if (EqualityComparer<TSprite?>.Default.Equals(_sprites[slot], sprite)) return slot;
        _sprites.Add(sprite);
        return _sprites.Count - 1;
    }

    /// <summary>Draws instances <paramref name="start"/> to <paramref name="end"/>, extending the previous batch when it shares sprite and blend.</summary>
    private void AddBatch(int slot, bool additive, int start, int end)
    {
        var sprite = _sprites[slot];
        if (_batches.Count > 0 && _batches[^1] is var last && last.Additive == additive && last.First + last.Count == start
            && EqualityComparer<TSprite?>.Default.Equals(last.Sprite, sprite))
            _batches[^1] = last with { Count = end - last.First };
        else _batches.Add(new ParticleBatch<TSprite>(sprite, additive, start, end - start));
    }

    private static ParticleInstance ToInstance(in Particle particle, ParticleEmitter emitter) => new()
    {
        PositionSize = new Vector4(particle.Position, particle.Size),
        Color = particle.Color,
        Rotation = particle.Rotation,
        SoftnessDistance = emitter.SoftnessDistance,
        Stretch = Stretch(in particle, emitter.VelocityStretch, emitter.MaxStretch),
    };

    /// <summary>
    /// The streak behind a particle: as long as the distance it covers in <paramref name="seconds"/> at its speed, at most
    /// <paramref name="max"/>, and no longer than the way it has come, so a newborn streak does not reach back past its emitter.
    /// </summary>
    private static Vector3 Stretch(in Particle particle, float seconds, float max)
    {
        if (seconds <= 0 || max <= 0) return Vector3.Zero;
        var speed = particle.Velocity.Length();
        if (speed < 1e-6f) return Vector3.Zero;
        return particle.Velocity * (MathF.Min(speed * MathF.Min(seconds, particle.Age), max) / speed);
    }

    private static void Grow<T>(ref T[] array, int length)
    {
        if (array.Length < length) Array.Resize(ref array, Math.Max(length, array.Length * 2));
    }
}
