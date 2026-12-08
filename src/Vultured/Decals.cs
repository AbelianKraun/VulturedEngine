using System.Numerics;

namespace Vultured;

/// <summary>Projects from local +Z into a box centered on the node.</summary>
public sealed record DecalSettings
{
    internal const int DefaultBudget = 256;

    public bool Enabled { get; init; } = true;
    public Vector3 Size { get; init; } = new(1, 1, 0.2f);
    public string? AlbedoTexture { get; init; }
    public string? NormalTexture { get; init; }
    public Vector4 Tint { get; init; } = Vector4.One;
    public float Blend { get; init; } = 1;
    public float AlbedoWeight { get; init; } = 1;
    public float NormalStrength { get; init; } = 1;
    public float Roughness { get; init; } = -1;
    public float Metallic { get; init; } = -1;
    public int SortOrder { get; init; }
    public uint ReceiveMask { get; init; } = 1;
    public float AngleStart { get; init; } = 45;
    public float AngleEnd { get; init; } = 75;
    public float FadeStart { get; init; } = 25;
    public float FadeEnd { get; init; } = 40;
    /// <summary>Paint for authored decals; the wet masks soak the receiver instead, as around water.</summary>
    internal DecalMask Mask { get; init; }
}

/// <summary>
/// How a decal changes its receivers. Paint blends the tint and maps. The wet masks multiply the albedo by the tint and
/// pull the roughness towards <see cref="DecalSettings.Roughness"/>, fully below the box height that
/// <see cref="DecalSettings.AlbedoWeight"/> gives (−0.5 bottom to 0.5 top) and fading out to the top, inside a
/// rectangle or the inscribed ellipse.
/// </summary>
internal enum DecalMask { Paint, WetRectangle, WetEllipse }

#if !VULTURED_BROWSER
public readonly record struct DecalMaterial(Texture? Albedo = null, Texture? Normal = null);
public readonly record struct DecalHandle(long Id);
public readonly record struct DecalInstance(Matrix4x4 Transform, DecalMaterial Material, DecalSettings Settings);

/// <summary>Scene-local pool for temporary decals. At capacity, spawning replaces the oldest decal.</summary>
public sealed class DecalPool
{
    public const int DefaultBudget = DecalSettings.DefaultBudget;
    public const int MaxBudget = 1024;
    private static readonly DecalSettings Defaults = new();
    private readonly List<Entry> _entries = [];
    private long _nextId;
    private int _budget = DefaultBudget;

    private readonly record struct Entry(DecalHandle Handle, DecalInstance Instance, float Remaining);

    public int Count => _entries.Count;
    public int Budget
    {
        get => _budget;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxBudget);
            _budget = value;
            if (_entries.Count > value) _entries.RemoveRange(0, _entries.Count - value);
        }
    }

    /// <param name="lifetime">Seconds of simulation time. Positive infinity keeps the decal until removal or eviction.</param>
    public DecalHandle Spawn(DecalMaterial material, Vector3 position, Vector3 normal, Vector3 size,
        float lifetime, DecalSettings? settings = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lifetime);
        if (float.IsNaN(lifetime)) throw new ArgumentOutOfRangeException(nameof(lifetime));
        if (!DecalProjection.ValidSize(size)) throw new ArgumentOutOfRangeException(nameof(size));
        var transform = DecalProjection.AtSurface(position, normal);
        if (_budget == 0) return default;
        if (_entries.Count == _budget) _entries.RemoveAt(0);
        var handle = new DecalHandle(++_nextId);
        _entries.Add(new Entry(handle, new DecalInstance(transform, material, (settings ?? Defaults) with { Size = size }), lifetime));
        return handle;
    }

    public bool TryGet(DecalHandle handle, out DecalInstance instance)
    {
        var index = Find(handle);
        instance = index >= 0 ? _entries[index].Instance : default;
        return index >= 0;
    }

    public bool Set(DecalHandle handle, DecalInstance instance)
    {
        var index = Find(handle);
        if (index < 0) return false;
        ArgumentNullException.ThrowIfNull(instance.Settings);
        _entries[index] = _entries[index] with { Instance = instance };
        return true;
    }

    public bool Remove(DecalHandle handle)
    {
        var index = Find(handle);
        if (index < 0) return false;
        _entries.RemoveAt(index);
        return true;
    }

    public void Clear() => _entries.Clear();

    internal void Update(float deltaSeconds)
    {
        if (!(deltaSeconds > 0) || _entries.Count == 0) return;
        var count = 0;
        foreach (ref var entry in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_entries))
        {
            var remaining = entry.Remaining - deltaSeconds;
            if (remaining > 0) _entries[count++] = entry with { Remaining = remaining };
        }
        _entries.RemoveRange(count, _entries.Count - count);
    }

    internal void Collect(List<DecalInstance> destination)
    {
        foreach (var entry in _entries)
            if (entry.Instance.Settings.Enabled) destination.Add(entry.Instance);
    }

    private int Find(DecalHandle handle)
    {
        for (var i = 0; i < _entries.Count; i++)
            if (_entries[i].Handle == handle) return i;
        return -1;
    }
}
#endif

internal static class DecalProjection
{
    public static bool ValidSize(Vector3 size) =>
        size.X > 0 && size.Y > 0 && size.Z > 0 && float.IsFinite(size.X + size.Y + size.Z);

    public static Matrix4x4 AtSurface(Vector3 position, Vector3 normal)
    {
        var length = normal.Length();
        if (!(length > 1e-6f) || !float.IsFinite(length)) throw new ArgumentOutOfRangeException(nameof(normal));
        var z = normal / length;
        var x = Vector3.Normalize(Vector3.Cross(MathF.Abs(z.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitZ, z));
        var y = Vector3.Cross(z, x);
        return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0,
            position.X, position.Y, position.Z, 1);
    }

#if !VULTURED_BROWSER
    public static Matrix4x4 Box(in DecalInstance decal) => Matrix4x4.CreateScale(decal.Settings.Size) * decal.Transform;
#endif

    public static bool TryUv(Vector3 position, Matrix4x4 worldToBox, out Vector2 uv)
    {
        var local = Vector3.Transform(position, worldToBox);
        uv = new Vector2(0.5f + local.X, 0.5f - local.Y);
        return MathF.Abs(local.X) <= .5f && MathF.Abs(local.Y) <= .5f && MathF.Abs(local.Z) <= .5f;
    }

    public static Vector2 AngleCosines(float start, float end)
    {
        start = Math.Clamp(start, 0, 89.9f);
        end = Math.Clamp(end, start + 0.05f, 90);
        return new Vector2(MathF.Cos(end * (MathF.PI / 180)), MathF.Cos(start * (MathF.PI / 180)));
    }

    public static float AngleFade(float normalDot, Vector2 cosines)
    {
        var t = Math.Clamp((normalDot - cosines.X) / (cosines.Y - cosines.X), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
