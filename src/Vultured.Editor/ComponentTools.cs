using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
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
        Change("component_set", "Attach or patch an Vultured component. Use component_types for settings and scene_inspect for nodes.", (scene, args) =>
        {
            var node = SceneEditing.Find(scene, args.Id("nodeId"));
            var type = ComponentEditing.Find(args.Text("component"));
            JsonObject patch = [];
            if (args.TryGetProperty("settings", out var settings) && settings.ValueKind != System.Text.Json.JsonValueKind.Null)
                patch = JsonNode.Parse(settings.GetRawText())?.AsObject() ?? throw new ArgumentException("settings must be an object.");
            return new { nodeId = node.Id, component = type.Name, settings = type.Set(node, patch, Assets) };
        }, [NodeId(), Value("component", "Component name from component_types."),
            new Parameter("settings", "object", "Partial settings. Vectors use objects with x, y and, when needed, z and w.", false)]),
        Change("component_remove", "Detach an authorable Vultured component from a node.", (scene, args) =>
        {
            var node = SceneEditing.Find(scene, args.Id("nodeId"));
            var component = ComponentEditing.Find(args.Text("component"));
            component.Remove(node);
            return new { nodeId = node.Id, component = component.Name };
        }, [NodeId(), Value("component", "Component name from component_types.")], destructive: true),
    ];
}
