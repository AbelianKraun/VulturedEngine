namespace Vultured;

/// <summary>
/// The project's sorting layers, drawn in list order: sprites of a later layer cover those of an earlier one, whatever their
/// distance. Scripts reach the running game's list through <c>App.SortingLayers</c>.
/// </summary>
public sealed class SortingLayers
{
    /// <summary>The layer that always exists. Sprites that name an unknown layer sort with it.</summary>
    public const string Default = "Default";
    public const int MaxCount = 256;

    private readonly List<string> _names = [];
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private int _default;

    public SortingLayers() => Set([Default]);

    /// <inheritdoc cref="Set"/>
    public SortingLayers(IEnumerable<string> names) => Set(names);

    /// <summary>The layers from back to front.</summary>
    public IReadOnlyList<string> Names => _names;

    /// <summary>Changes with the list, so sprites know when to look their layer up again.</summary>
    internal int Version { get; private set; }

    public bool Contains(string name) => _index.ContainsKey(name);

    /// <summary>Position of <paramref name="name"/> in the list, or that of <see cref="Default"/> when there is no such layer.</summary>
    public int IndexOf(string? name) => name is not null && _index.TryGetValue(name, out var index) ? index : _default;

    /// <summary>Replaces the list, from back to front.</summary>
    /// <exception cref="ArgumentException">A name is empty, repeated or too long, or <see cref="Default"/> is missing.</exception>
    public void Set(IEnumerable<string> names)
    {
        var list = names.ToArray();
        Validate(list);
        _names.Clear();
        _names.AddRange(list);
        _index.Clear();
        for (var index = 0; index < list.Length; index++) _index[list[index]] = index;
        _default = _index[Default];
        Version++;
    }

    /// <summary>Adds a layer in front of the others, or at <paramref name="index"/>.</summary>
    public void Add(string name, int? index = null)
    {
        var list = new List<string>(_names);
        list.Insert(Math.Clamp(index ?? list.Count, 0, list.Count), name);
        Set(list);
    }

    /// <summary>Moves a layer to <paramref name="index"/> in the list.</summary>
    public void Move(string name, int index)
    {
        if (!Contains(name)) throw new ArgumentException($"There is no sorting layer '{name}'.", nameof(name));
        var list = new List<string>(_names);
        list.Remove(name);
        list.Insert(Math.Clamp(index, 0, list.Count), name);
        Set(list);
    }

    /// <summary>Removes a layer; its sprites sort with <see cref="Default"/>. False when there is no such layer.</summary>
    public bool Remove(string name)
    {
        if (name == Default) throw new ArgumentException($"The '{Default}' sorting layer cannot be removed.", nameof(name));
        if (!Contains(name)) return false;
        Set(_names.Where(item => item != name).ToArray());
        return true;
    }

    internal static void Validate(IReadOnlyCollection<string> names)
    {
        if (names.Count > MaxCount) throw new ArgumentException($"A project has at most {MaxCount} sorting layers.");
        if (names.Any(name => string.IsNullOrWhiteSpace(name) || name.Length > 64 || name.Any(char.IsControl)))
            throw new ArgumentException("A sorting layer needs a name of up to 64 printable characters.");
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Count) throw new ArgumentException("Sorting layer names must be unique.");
        if (!names.Contains(Default)) throw new ArgumentException($"The sorting layers must include '{Default}'.");
    }
}
