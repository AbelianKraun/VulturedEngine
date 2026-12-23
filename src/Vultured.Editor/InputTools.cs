using System.Text.Json;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] InputTools() =>
    [
        Sync("input_controls", "List the controls a binding can name, with their device and kind. On-screen controls are Touch/Stick:Name and Touch/Button:Name.", true, a =>
        {
            var device = a.TextOrNull("device") is { } text ? Enum.Parse<InputDeviceKind>(text, ignoreCase: true) : (InputDeviceKind?)null;
            return new
            {
                controls = InputControl.All.Where(control => device is null || control.Device == device).Select(control => new
                {
                    control.Path, device = control.Device.ToString(), kind = control.Kind.ToString(), name = control.DisplayName(), glyph = control.Glyph(),
                }).ToArray(),
            };
        }, [Value("device", "KeyboardMouse, Gamepad or Touch. Defaults to all.", false)]),
        Sync("input_map_read", "Read the action sets, actions and bindings of an input actions asset.", true, a =>
        {
            var key = InputMapKey(a);
            return new { asset = key, projectDefault = key == project.Settings.InputMap, map = Assets.ReadInputMap(key) };
        }, [InputMapPath()]),
        Sync("input_map_write", "Create or replace an input actions asset. Without 'map' it starts with common gameplay and menu actions.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var map = a.TryGetProperty("map", out var value) && value.ValueKind != JsonValueKind.Null ? InputActionMap.Parse(value.GetRawText()) : InputActionMap.Starter();
            Assets.WriteInputMap(key, map, a.Flag("overwrite") ?? false);
            return new { asset = key, map };
        }, [Value("asset", $"Path relative to Assets, ending in {InputActionMap.Extension}."),
            new Parameter("map", "object", "Sets of actions with bindings, in the shape input_map_read returns.", false),
            Flag("overwrite", "Replace an existing asset.", false)]),
        Sync("input_map_use", "Choose the input actions asset the game starts with as App.Input, or none.", false, a =>
            new { inputMap = project.SetInputMap(a.TextOrNull("asset")).InputMap },
            [Value("asset", $"Path relative to Assets, ending in {InputActionMap.Extension}. Omit for none.", false)]),
        Sync("input_action_set", "Add an action to an input actions asset, or replace its type, bindings or set.", false, a =>
            EditInputMap(a, map =>
            {
                var name = a.Text("action");
                var action = map.Find(name) ?? new(name);
                if (a.TextOrNull("type") is { } type) action = action with { Type = Enum.Parse<InputActionType>(type, ignoreCase: true) };
                if (a.TryGetProperty("bindings", out var bindings) && bindings.ValueKind != JsonValueKind.Null)
                    action = action with { Bindings = bindings.Deserialize<InputBinding[]>(Workspace.Json)! };
                return map.With(action, a.TextOrNull("set"));
            }),
            [Value("action", "Action name, unique in the asset."), Value("type", "Button, Axis or Vector. A new action is a Button.", false),
                Value("set", "Action set, created when there is none. Defaults to the set it is in, or the first one.", false),
                new Parameter("bindings", "array", "All bindings: objects with path, or with up, down, left and right, or negative and positive; and deadZone and scale.", false, ElementType: "object"),
                InputMapPath()]),
        Sync("input_action_remove", "Remove an action from an input actions asset.", false, a =>
            EditInputMap(a, map => map.Find(a.Text("action")) is null ? throw new ArgumentException($"There is no action '{a.Text("action")}'.") : map.Without(a.Text("action"))),
            [Value("action", "Action name."), InputMapPath()], destructive: true),
        Sync("input_binding_set", "Bind one control of an action, or remove a binding when 'path' is left out.", false, a =>
            EditInputMap(a, map =>
            {
                var action = map.Find(a.Text("action")) ?? throw new ArgumentException($"There is no action '{a.Text("action")}'.");
                var index = a.Index("binding") ?? action.Bindings.Length;
                if (index < 0 || index > action.Bindings.Length)
                    throw new ArgumentException($"'{action.Name}' has {action.Bindings.Length} bindings, so {index} is not one of them.");
                var part = a.TextOrNull("part");
                var path = a.TextOrNull("path") is { } text ? InputControl.Parse(text).Path : null;
                var bindings = action.Bindings.ToList();
                var binding = (index < bindings.Count ? bindings[index] : new()).With(part, path);
                binding = binding with { DeadZone = a.Number("deadZone") ?? binding.DeadZone, Scale = a.Number("scale") ?? binding.Scale };
                if (index < bindings.Count) bindings.RemoveAt(index);
                if (binding.Path is not null || binding.IsComposite) bindings.Insert(index, binding);
                return map.With(action with { Bindings = [.. bindings] });
            }),
            [Value("action", "Action name."), new Parameter("binding", "integer", "Position of the binding, from 0. Omit to add one.", false),
                Value("part", "Part of a composite: up, down, left, right, negative or positive.", false),
                Value("path", "Control path from input_controls.", false), new Parameter("deadZone", "number", "Stick or trigger travel that counts as zero, 0 to 0.95.", false),
                new Parameter("scale", "number", "Factor for the value; negative inverts it.", false), InputMapPath()]),
    ];

    private static Parameter InputMapPath() =>
        Value("asset", $"Path relative to Assets, ending in {InputActionMap.Extension}. Defaults to the project's.", false);

    private string InputMapKey(JsonElement a) => a.TextOrNull("asset") ?? project.Settings.InputMap
        ?? throw new ArgumentException("The project settings name no input actions. Give 'asset', or choose one with input_map_use.");

    private object EditInputMap(JsonElement a, Func<InputActionMap, InputActionMap> edit)
    {
        using var locked = project.Lock();
        var key = InputMapKey(a);
        var map = edit(Assets.ReadInputMap(key));
        Assets.WriteInputMap(key, map, overwrite: true);
        return new { asset = key, map };
    }
}
