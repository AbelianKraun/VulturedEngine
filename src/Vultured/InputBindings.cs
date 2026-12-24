using Silk.NET.Input;

namespace Vultured;

/// <summary>Named keyboard bindings shared by all scenes in a play session.</summary>
public sealed class InputBindings(Func<Key, bool> isKeyDown)
{
    private readonly Dictionary<string, Key> _keys = new(StringComparer.Ordinal);

    public Key? Get(string name) => _keys.TryGetValue(name, out var key) ? key : null;
    public bool IsDown(string name) => _keys.TryGetValue(name, out var key) && isKeyDown(key);
    public bool Remove(string name) => _keys.Remove(name);
    /// <summary>Whether a key of the keyboard is down, whoever it is meant for.</summary>
    internal bool IsDown(Key key) => isKeyDown(key);

    public void Set(string name, Key key)
    {
        Validate(name, key);
        _keys[name] = key;
    }

    internal static void Validate(string name, Key key)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Length > 64 || key == Key.Unknown || !Enum.IsDefined(key))
            throw new ArgumentException("Enter an action name of up to 64 characters and a valid keyboard key.");
    }
}
