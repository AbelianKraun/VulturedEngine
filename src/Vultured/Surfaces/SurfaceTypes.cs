namespace Vultured;

/// <summary>The surface types of a running scene, by the name colliders give them: an asset key, or a name a script registered.</summary>
public sealed class SurfaceTypes
{
    private readonly Dictionary<string, SurfaceType> _registered = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SurfaceType?> _loaded = new(StringComparer.Ordinal);

    /// <summary>Reads an asset, or returns null when there is none.</summary>
    internal Func<string, SurfaceType?>? Resolve { get; set; }

    /// <summary>Changes when a name means something else.</summary>
    internal int Version { get; private set; }

    /// <summary>The names scripts registered.</summary>
    public IReadOnlyCollection<string> Registered => _registered.Keys;

    /// <summary>The type with a registered name or an asset key, or null. A name that means nothing is logged once.</summary>
    public SurfaceType? Get(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (_registered.TryGetValue(name, out var type) || _loaded.TryGetValue(name, out type)) return type;
        // Whoever reads assets is not there yet, so nothing is known about the name.
        if (Resolve is null) return null;
        try { type = Resolve(name); }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or KeyNotFoundException or UnauthorizedAccessException)
        {
            Log.Write(LogLevel.Warning, $"Surface type '{name}': {error.Message}", new(LogTopic.Game));
            return _loaded[name] = null;
        }
        if (type is null) Log.Write(LogLevel.Warning, $"There is no surface type '{name}'.", new(LogTopic.Game));
        return _loaded[name] = type is null ? null : type with { Key = name };
    }

    /// <summary>
    /// Gives a type a name that colliders can use, or replaces the type a name or an asset key stands for. What names it
    /// takes the new friction and bounce from the next physics step.
    /// </summary>
    /// <returns>The registered copy, with its <see cref="SurfaceType.Key"/>.</returns>
    /// <exception cref="ArgumentException">The name is empty or a value of the type is out of range.</exception>
    public SurfaceType Register(string name, SurfaceType type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(type);
        type.Validate();
        Version++;
        return _registered[name] = type with { Key = name };
    }

    /// <summary>Forgets a registered name. A name that is also an asset key means the asset again.</summary>
    public bool Remove(string name)
    {
        if (!_registered.Remove(name)) return false;
        Version++;
        return true;
    }
}
