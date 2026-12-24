using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private static readonly Parameter[] Targets =
    [
        new("nodeId", "string", "Node ID from scene_inspect.", false),
        new("nodeIds", "array", "Several node IDs instead of nodeId. The change applies to all of them or to none.", false, ElementType: "string"),
    ];

    private Operation[] ComponentTools() =>
    [
        Sync("component_types", "List authorable component types, optional settings, defaults and valid enum values.", true, _ =>
            new
            {
                components = ComponentEditing.Types.Select(component => new
                {
                    component.Name, component.Label, defaults = component.Default,
                    fields = component.Fields.Select(field => field.Describe()).ToArray(),
                }).ToArray(),
            }),
        Change("component_set", "Attach or patch an Vultured component on one or several nodes. Use component_types for settings and scene_inspect for nodes. A new component starts from the project's default preset, if it has one.", (scene, args) =>
        {
            var type = ComponentEditing.Find(args.Text("component"));
            JsonObject patch = [];
            if (args.TryGetProperty("settings", out var settings) && settings.ValueKind != JsonValueKind.Null)
                patch = JsonNode.Parse(settings.GetRawText())?.AsObject() ?? throw new ArgumentException("settings must be an object.");
            return EachTarget(scene, args, node =>
            {
                var set = ComponentEditing.Set(node, type, patch, Assets);
                CheckShaderParameters(node, set, patch);
                return new { nodeId = node.Id, component = type.Name, settings = set };
            });
        }, [.. Targets, Value("component", "Component name from component_types."),
            new Parameter("settings", "object", "Partial settings. Vectors use objects with x, y and, when needed, z and w.", false)]),
        Change("component_remove", "Detach an authorable Vultured component from one or several nodes.", (scene, args) =>
        {
            var component = ComponentEditing.Find(args.Text("component"));
            return EachTarget(scene, args, node =>
            {
                component.Remove(node);
                return new { nodeId = node.Id, component = component.Name };
            });
        }, [.. Targets, Value("component", "Component name from component_types.")], destructive: true),
        Sync("preset_list", "List the component presets of the project with their values and which are the default for new components.", true, args =>
        {
            var type = args.TextOrNull("component") is { } name ? ComponentEditing.Find(name) : null;
            return new { presets = ComponentPresets.List(Assets).Where(preset => type is null || preset.Type == type).Select(Describe).ToArray() };
        }, [Value("component", "Only the presets of this component.", false)]),
        Sync("preset_save", "Save the component values of a node as a named preset in Assets/Presets.", false, args =>
        {
            using var locked = project.Lock();
            var node = SceneEditing.Find(project.Load(args.Text("scene")).Scene, args.Id("nodeId"));
            var type = ComponentEditing.Find(args.Text("component"));
            var settings = type.Get(node) ?? throw new ArgumentException($"{node.Name} has no {type.Label}.");
            var preset = ComponentPresets.Save(Assets, args.Text("name"), type, settings, args.Flag("overwrite") ?? false);
            if (args.Flag("default") is { } start && start != preset.Default)
            {
                ComponentPresets.SetDefault(Assets, type, start ? preset : null);
                preset = preset with { Default = start };
            }
            return Describe(preset);
        }, [Scene(), NodeId(), Value("component", "Component name from component_types."), Value("name", "Preset name."),
            Flag("overwrite", "Replace a preset with this name.", false), Flag("default", "Start every new component of this type with the preset.", false)]),
        Change("preset_apply", "Apply a component preset to one or several nodes, attaching the component where it is missing.", (scene, args) =>
        {
            var preset = ComponentPresets.Find(Assets, args.Text("preset"));
            return EachTarget(scene, args, node =>
            {
                ComponentEditing.Apply([node], preset.Type, preset.Values, Assets);
                return new { nodeId = node.Id, component = preset.Type.Name, preset = preset.Key, settings = preset.Type.Get(node) };
            });
        }, [.. Targets, Value("preset", "Preset name, or its path from preset_list.")]),
        Sync("preset_default", "Choose the preset that new components of a type start with, or go back to the built-in values.", false, args =>
        {
            using var locked = project.Lock();
            var type = ComponentEditing.Find(args.Text("component"));
            var preset = args.TextOrNull("preset") is { } name ? ComponentPresets.Find(Assets, name) : null;
            ComponentPresets.SetDefault(Assets, type, preset);
            return new { component = type.Name, preset = preset?.Key };
        }, [Value("component", "Component name from component_types."), Value("preset", "Preset name or path. Omit it for the built-in values.", false)]),
    ];

    private static object Describe(ComponentPreset preset) =>
        new { preset.Name, asset = preset.Key, component = preset.Type.Name, preset.Default, settings = preset.Values };

    /// <summary>
    /// Runs <paramref name="change"/> on the node or nodes the arguments name. One <c>nodeId</c> returns its own result,
    /// <c>nodeIds</c> a list of them.
    /// </summary>
    /// <summary>Refuses a name the shader of the node does not declare, which would change nothing. Saved ones the patch leaves alone pass.</summary>
    private void CheckShaderParameters(Node node, object settings, JsonObject patch)
    {
        var (given, values) = settings switch
        {
            SurfaceSettings surface => (patch[ComponentField.ShaderParameters], surface.ShaderParameters),
            MeshRendererSettings renderer => ((patch["overrides"] as JsonObject)?[ComponentField.ShaderParameters], renderer.Overrides?.ShaderParameters),
            _ => default,
        };
        if (given is not JsonObject names || values is null) return;
        var changed = new ShaderValues();
        foreach (var (name, value) in values)
            if (names.ContainsKey(name)) changed = changed.With(name, value);
        if (changed.Count == 0) return;
        if (ShaderCook.Surface(node, Assets)?.Shader is not { } shader) throw new ArgumentException($"The material of {node.Name} has no custom shader for the parameters {string.Join(", ", changed.Keys)}.");
        Assets.ValidateShaderParameters(shader, changed);
    }

    private static object EachTarget(Scene scene, JsonElement args, Func<Node, object> change)
    {
        var single = args.TextOrNull("nodeId") is not null;
        var ids = args.Strings("nodeIds");
        if (single == ids is { Length: > 0 }) throw new ArgumentException("Pass either nodeId or a non-empty nodeIds.");
        if (single) return change(SceneEditing.Find(scene, args.Id("nodeId")));
        var nodes = ids!.Select(id => SceneEditing.Find(scene, Guid.TryParse(id, out var parsed) ? parsed
            : throw new ArgumentException($"'{id}' is not a node ID."))).Distinct().ToArray();
        return new
        {
            nodes = nodes.Select(node =>
            {
                try { return change(node); }
                catch (ArgumentException error) { throw new ArgumentException($"{node.Name}: {error.Message}", error); }
            }).ToArray(),
        };
    }
}
