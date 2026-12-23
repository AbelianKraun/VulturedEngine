using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>What an action gives a script: on or off, a number, or a direction.</summary>
public enum InputActionType { Button, Axis, Vector }

/// <summary>What the player's options (<c>App.Options</c>) do to an action.</summary>
public enum InputActionRole
{
    Normal,
    /// <summary>An axis or vector that turns the camera or aims: sensitivity and, for a vector, inverted Y apply.</summary>
    Look,
    /// <summary>A button that is held, such as sprint or crouch: the player can have it stay down from one press to the next.</summary>
    Hold,
}

/// <summary>
/// One way to drive an action: a single control in <paramref name="Path"/>, or a composite of buttons. A composite of
/// <paramref name="Up"/>, <paramref name="Down"/>, <paramref name="Left"/> and <paramref name="Right"/> makes a vector no
/// longer than 1; <paramref name="Negative"/> and <paramref name="Positive"/> make an axis. Paths are those of
/// <see cref="InputControl.All"/>, such as <c>Key/Space</c>, <c>Mouse/Left</c> and <c>Pad/LeftStick</c>, and the on-screen
/// controls <c>Touch/Stick:Name</c> and <c>Touch/Button:Name</c>.
/// </summary>
/// <param name="DeadZone">Stick or trigger travel that counts as zero, from 0 to 0.95. Null takes 0.2 for sticks and 0.1 for triggers.</param>
/// <param name="Scale">Multiplies the value; negative turns an axis or vector round.</param>
public sealed record InputBinding(string? Path = null, string? Up = null, string? Down = null, string? Left = null, string? Right = null,
    string? Negative = null, string? Positive = null, float? DeadZone = null, float Scale = 1)
{
    /// <summary>The names of the parts of a composite, as <see cref="Part"/> and rebinding take them.</summary>
    public static IReadOnlyList<string> PartNames { get; } = ["up", "down", "left", "right", "negative", "positive"];

    [JsonIgnore]
    public bool IsComposite => PartNames.Any(part => Part(part) is not null);

    /// <summary>The path of the part, or of the single control when <paramref name="part"/> is null.</summary>
    public string? Part(string? part) => part switch
    {
        null => Path,
        "up" => Up,
        "down" => Down,
        "left" => Left,
        "right" => Right,
        "negative" => Negative,
        "positive" => Positive,
        _ => throw new ArgumentException($"A binding has no part '{part}'. Use {string.Join(", ", PartNames)}."),
    };

    /// <summary>This binding with another control, or none when <paramref name="path"/> is null, in the part.</summary>
    public InputBinding With(string? part, string? path) => part switch
    {
        null => this with { Path = path },
        "up" => this with { Up = path },
        "down" => this with { Down = path },
        "left" => this with { Left = path },
        "right" => this with { Right = path },
        "negative" => this with { Negative = path },
        "positive" => this with { Positive = path },
        _ => throw new ArgumentException($"A binding has no part '{part}'. Use {string.Join(", ", PartNames)}."),
    };
}

/// <summary>A named action and what drives it. The strongest of its bindings wins.</summary>
public sealed record InputActionSettings(string Name, InputActionType Type = InputActionType.Button, InputBinding[]? Bindings = null)
{
    public InputBinding[] Bindings { get; init; } = Bindings ?? [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public InputActionRole Role { get; init; }
}

/// <summary>Actions that are switched on and off together, such as those of the game and those of a menu.</summary>
/// <param name="Enabled">Whether the set is on when the game starts.</param>
public sealed record InputActionSet(string Name, bool Enabled = true, InputActionSettings[]? Actions = null)
{
    public InputActionSettings[] Actions { get; init; } = Actions ?? [];
}

/// <summary>
/// The actions of a game, kept as a <c>.input.json</c> asset. The project settings name the one <c>App.Input</c> starts
/// with, and a script can load another. Action names are unique in the whole map.
/// </summary>
public sealed record InputActionMap(InputActionSet[]? Sets = null)
{
    public const string Extension = ".input.json";

    public InputActionSet[] Sets { get; init; } = Sets ?? [];

    /// <exception cref="InvalidDataException">The text is not a map.</exception>
    /// <exception cref="ArgumentException">The map breaks a rule of <see cref="Validate"/>.</exception>
    public static InputActionMap Parse(string json)
    {
        InputActionMap? map;
        try { map = JsonSerializer.Deserialize(json, InputActionJson.Default.InputActionMap); }
        catch (JsonException error) { throw new InvalidDataException($"The input actions cannot be read. {error.Message}", error); }
        (map ?? throw new InvalidDataException("The input actions are empty.")).Validate();
        return map;
    }

    public string ToJson() => JsonSerializer.Serialize(this, InputActionJson.Default.InputActionMap);

    /// <summary>Actions most games need, as a start for a new asset.</summary>
    public static InputActionMap Starter() => new([
        new("Gameplay", true, [
            new("Move", InputActionType.Vector, [
                new(Up: "Key/W", Down: "Key/S", Left: "Key/A", Right: "Key/D"),
                new(Up: "Key/Up", Down: "Key/Down", Left: "Key/Left", Right: "Key/Right"),
                new("Pad/LeftStick"), new("Touch/Stick:Move")]),
            new("Look", InputActionType.Vector, [new("Mouse/Delta", Scale: 0.1f), new("Pad/RightStick")]) { Role = InputActionRole.Look },
            new("Jump", InputActionType.Button, [new("Key/Space"), new("Pad/A"), new("Touch/Button:Jump")]),
            new("Fire", InputActionType.Button, [new("Mouse/Left"), new("Pad/RightTrigger")]),
        ]),
        new("Menu", false, [
            new("Navigate", InputActionType.Vector, [
                new(Up: "Key/Up", Down: "Key/Down", Left: "Key/Left", Right: "Key/Right"), new("Pad/DPad")]),
            new("Submit", InputActionType.Button, [new("Key/Enter"), new("Pad/A")]),
            new("Cancel", InputActionType.Button, [new("Key/Escape"), new("Pad/B")]),
        ]),
    ]);

    public InputActionSettings? Find(string action) => Sets.SelectMany(set => set.Actions).FirstOrDefault(candidate => candidate.Name == action);

    /// <summary>
    /// The map with the action added, or in the place of the one of that name. <paramref name="set"/> moves it, and is made
    /// when there is none; null keeps the set it has, or takes the first one.
    /// </summary>
    /// <exception cref="ArgumentException">The action is not valid.</exception>
    public InputActionMap With(InputActionSettings action, string? set = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        var current = Sets.FirstOrDefault(candidate => candidate.Actions.Any(other => other.Name == action.Name));
        set ??= (current ?? Sets.FirstOrDefault())?.Name ?? "Gameplay";
        var sets = current?.Name == set ? Sets : Without(action.Name).Sets;
        if (!sets.Any(candidate => candidate.Name == set)) sets = [.. sets, new(set)];
        var map = new InputActionMap([.. sets.Select(candidate => candidate.Name != set ? candidate : candidate with
        {
            Actions = candidate == current ? [.. candidate.Actions.Select(other => other.Name == action.Name ? action : other)]
                : [.. candidate.Actions, action],
        })]);
        map.Validate();
        return map;
    }

    /// <summary>The map without the action. A set that is left empty stays.</summary>
    public InputActionMap Without(string action) =>
        new([.. Sets.Select(set => set with { Actions = [.. set.Actions.Where(candidate => candidate.Name != action)] })]);

    /// <exception cref="ArgumentException">A name repeats or is not valid, a path names no control, or a control does not suit its action.</exception>
    public void Validate()
    {
        var sets = new HashSet<string>(StringComparer.Ordinal);
        var actions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var set in Sets)
        {
            if (set is null) throw new ArgumentException("An action set is empty.");
            CheckName(set.Name, "action set");
            if (!sets.Add(set.Name)) throw new ArgumentException($"Two action sets are called '{set.Name}'.");
            foreach (var action in set.Actions)
            {
                if (action is null) throw new ArgumentException($"The set '{set.Name}' has an empty action.");
                CheckName(action.Name, "action");
                if (!actions.Add(action.Name)) throw new ArgumentException($"Two actions are called '{action.Name}'.");
                if (!Enum.IsDefined(action.Type)) throw new ArgumentException($"The action '{action.Name}' has an unknown type.");
                if (!Enum.IsDefined(action.Role)) throw new ArgumentException($"The action '{action.Name}' has an unknown role.");
                if (action.Role == InputActionRole.Look && action.Type == InputActionType.Button)
                    throw new ArgumentException($"'{action.Name}' is a Button action. The role Look is for an Axis or Vector.");
                if (action.Role == InputActionRole.Hold && action.Type != InputActionType.Button)
                    throw new ArgumentException($"'{action.Name}' is a {action.Type} action. The role Hold is for a Button.");
                foreach (var binding in action.Bindings) Check(action, binding ?? throw new ArgumentException($"The action '{action.Name}' has an empty binding."));
            }
        }
    }

    internal static void CheckName(string? name, string what)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Length > 64)
            throw new ArgumentException($"Give every {what} a name of up to 64 characters without spaces at its ends.");
    }

    internal static void Check(InputActionSettings action, InputBinding binding)
    {
        if (binding.DeadZone is { } zone && zone is not (>= 0 and <= 0.95f))
            throw new ArgumentException($"The dead zone of '{action.Name}' must be from 0 to 0.95.");
        if (!float.IsFinite(binding.Scale)) throw new ArgumentException($"The scale of '{action.Name}' must be a finite number.");
        if (binding.Path is not null && binding.IsComposite)
            throw new ArgumentException($"A binding of '{action.Name}' has both a path and composite parts.");
        CheckControl(action, null, binding.Path);
        foreach (var part in InputBinding.PartNames) CheckControl(action, part, binding.Part(part));
    }

    /// <summary>Checks that the control exists and gives the kind of value the action, or the part of its composite, takes.</summary>
    internal static void CheckControl(InputActionSettings action, string? part, string? path)
    {
        if (part is not null && path is not null && Array.IndexOf(Parts(action.Type), part) < 0)
            throw new ArgumentException($"'{action.Name}' is a {action.Type} action, which has no part '{part}'.");
        if (string.IsNullOrEmpty(path)) return;
        var control = InputControl.Parse(path);
        if (!control.Suits(action.Type, part))
            throw new ArgumentException($"'{path}' is a {control.Kind} control, which cannot drive {(part is null ? $"the {action.Type} action" : $"the part '{part}' of")} '{action.Name}'.");
    }

    /// <summary>The composite parts an action of this type can have.</summary>
    internal static string[] Parts(InputActionType type) => type switch
    {
        InputActionType.Vector => ["up", "down", "left", "right"],
        InputActionType.Axis => ["negative", "positive"],
        _ => [],
    };
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true, WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(InputActionMap))]
internal sealed partial class InputActionJson : JsonSerializerContext;
