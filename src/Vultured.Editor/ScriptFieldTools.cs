using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] ScriptFieldTools() =>
    [
        Async("script_fields", "Compile project C# and list the editable fields of its behaviours. With scene and nodeId, list the values on that node.",
            true, async (args, token) =>
        {
            var fields = await CompileScriptFields(token);
            if (args.TextOrNull("scene") is not { } scene)
                return new { behaviours = fields.Select(entry => new { type = entry.Key, fields = entry.Value.Select(DescribeField).ToArray() }).ToArray() };
            var node = SceneEditing.Find(project.Load(scene).Scene, args.Id("nodeId"));
            return new { nodeId = node.Id, behaviours = node.Behaviours.Select(type => DescribeBehaviour(node, type, fields)).ToArray() };
        }, [Scene(required: false), Value("nodeId", "Node UUID from scene_inspect. Required with scene.", false)]),
        Async("script_field_set", "Set field values of a behaviour on a node. Use script_fields for the names, types and defaults.", false, async (args, token) =>
        {
            var fields = await CompileScriptFields(token);
            return project.Edit(args.Text("scene"), args.TextOrNull("expectedRevision"), scene => SetScriptFields(scene, args, fields));
        }, [Scene(), NodeId(), Value("type", "Fully qualified C# type attached to the node, e.g. MyGame.Rotate. The namespace is the scriptNamespace of the project settings, or Scripts without one."),
            new Parameter("fields", "object", "Values by field name. Null goes back to the script's default. Vectors use objects with x, y, z and w, "
                + "rotations are quaternions, nodes are UUIDs and assets are paths under Assets."),
            Value("expectedRevision", "Apply only to this revision from scene_inspect.", false)]),
    ];

    private object SetScriptFields(Scene scene, JsonElement args, Dictionary<string, ScriptField[]> fields)
    {
        var node = SceneEditing.Find(scene, args.Id("nodeId"));
        var type = args.Text("type");
        if (!fields.TryGetValue(type, out var known)) throw new ArgumentException($"No compiled behaviour is named '{type}'.");
        var patch = JsonNode.Parse(args.GetProperty("fields").GetRawText()) as JsonObject ?? throw new ArgumentException("fields must be an object.");
        foreach (var (name, value) in patch)
        {
            // Null also clears a leftover value whose field is gone from the script.
            if (Array.Find(known, field => field.Name == name) is { } field) ScriptFieldEditing.Set(scene, node, type, field, value, Assets);
            else if (value is null && node.StoredBehaviourField(type, name) is not null) node.ClearBehaviourField(type, name);
            else throw new ArgumentException($"{type} has no editable field '{name}'.");
        }
        return DescribeBehaviour(node, type, fields);
    }

    private async Task<Dictionary<string, ScriptField[]>> CompileScriptFields(CancellationToken token)
    {
        var assembly = new ScriptAssembly((await Scripts.Compile(token)).Assembly);
        try { return assembly.DescribeFields(); }
        finally { assembly.Unload(); }
    }

    private static object DescribeField(ScriptField field) => new
    {
        field.Name, type = field.Kind.ToString(), field.Default, field.Min, field.Max, field.Values,
        asset = field.Asset?.ToString(), field.Header, field.Tooltip, hidden = field.Hidden ? true : (bool?)null,
    };

    private static object DescribeBehaviour(Node node, string type, Dictionary<string, ScriptField[]> compiled)
    {
        var fields = compiled.GetValueOrDefault(type);
        return new
        {
            type,
            compiled = fields is not null,
            values = fields?.ToDictionary(field => field.Name, field => ScriptFieldEditing.Value(node, type, field)),
            saved = node.BehaviourFields?.GetValueOrDefault(type),
            unused = fields is null ? null : ScriptFieldEditing.Unused(node, type, fields).Select(entry => entry.Reason).ToArray(),
        };
    }
}
