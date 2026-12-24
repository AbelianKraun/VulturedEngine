using System.Text.Json.Nodes;

namespace Vultured;

/// <summary>
/// The variables of the game's dialogues, as <c>App.Dialogue.Variables</c>. All dialogues share them, they last from scene
/// to scene and are saved with <c>App.Saves</c>. One that nothing has set yet has the start value of the last started
/// dialogue that declares it.
/// </summary>
public sealed class DialogueVariables
{
    /// <summary>The section of <c>App.Saves.Data</c> that keeps them.</summary>
    public const string SaveKey = "vultured.dialogue";

    private readonly Func<SaveSection?> _data;
    private readonly ScriptEvent<string> _changed = new();
    private readonly Dictionary<string, DialogueValue> _defaults = new(StringComparer.Ordinal);

    internal DialogueVariables(Func<SaveSection?> data) => _data = data;

    /// <summary>A variable got another value; the event names it. Loading a save does not raise it.</summary>
    public event Action<string> Changed { add => _changed.Add(value); remove => _changed.Remove(value); }

    // A load replaces the data, so the section is looked up every time, and reading does not create it.
    private JsonObject? Stored => _data()?.Json.TryGetPropertyValue(SaveKey, out var json) == true ? json as JsonObject : null;

    /// <summary>The names of the variables that something has set, or that a started dialogue declares.</summary>
    public IReadOnlyList<string> Names => [.. (Stored?.Select(entry => entry.Key) ?? []).Union(_defaults.Keys, StringComparer.Ordinal)];

    private (JsonObject? Of, int Version, JsonObject? Copy) _moment;
    private int _version;

    /// <summary>A copy of what is set. The same one comes back until a value changes.</summary>
    internal JsonObject? Moment()
    {
        var stored = Stored;
        if (_moment.Of != stored || _moment.Version != _version) _moment = (stored, _version, stored?.DeepClone() as JsonObject);
        return _moment.Copy;
    }

    /// <summary>Goes back to a copy. As after loading a save, nobody hears of it.</summary>
    internal void Return(JsonObject? copy)
    {
        if (Moment() == copy || _data() is not { } data) return;
        if (copy is null) data.Json.Remove(SaveKey);
        else data.Json[SaveKey] = copy.DeepClone();
        _moment = (Stored, _version, copy);
    }

    /// <summary>Whether something has set it since the game or the save began.</summary>
    public bool IsSet(string name) => Stored?.ContainsKey(name) == true;

    /// <summary>The value of a variable; an unknown one is false, which is also 0.</summary>
    public DialogueValue this[string name]
    {
        get => Read(Stored?[name]) ?? _defaults.GetValueOrDefault(name);
        set
        {
            if (!DialogueExpression.IsName(name)) throw new ArgumentException($"'{name}' is not a variable name: use letters, digits, _ and dots.", nameof(name));
            var before = this[name];
            if (IsSet(name) && before == value && before.Kind == value.Kind) return;
            var section = (_data() ?? throw new InvalidOperationException("This host keeps no variables.")).Section(SaveKey);
            switch (value.Kind)
            {
                case DialogueValueKind.Flag: section.Set(name, value.Flag); break;
                case DialogueValueKind.Number: section.Set(name, value.Number); break;
                default: section.Set(name, value.Text); break;
            }
            _version++;
            if (before != value) _changed.Raise(name);
        }
    }

    /// <summary>Forgets what was set, so that the variable has its start value again.</summary>
    public void Reset(string name)
    {
        var before = this[name];
        if (!IsSet(name) || !_data()!.Section(SaveKey).Remove(name)) return;
        _version++;
        if (this[name] != before) _changed.Raise(name);
    }

    /// <summary>Forgets every value, as for a new game.</summary>
    public void Clear()
    {
        foreach (var name in Stored?.Select(entry => entry.Key).ToArray() ?? []) Reset(name);
    }

    internal void Declare(DialogueAsset asset)
    {
        foreach (var variable in asset.Variables) _defaults[variable.Name] = variable.Value;
    }

    private static DialogueValue? Read(JsonNode? json) => json is not JsonValue value ? null
        : value.TryGetValue<bool>(out var flag) ? flag
        : value.TryGetValue<string>(out var text) ? text
        : double.TryParse(value.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : null;
}
