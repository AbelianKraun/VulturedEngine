using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    /// <summary>The operations on a scene that <c>play_set</c> runs on the game: they change nodes or settings and neither add nor remove objects.</summary>
    private static readonly string[] LiveOperations =
    [
        "node_update", "nodes_transform", "node_labels_set", "component_set", "component_remove", "preset_apply", "model_variant", "face_set",
        "environment_set", "presentation_set", "cameras_set", "weather_set", "physics_2d_set", "surface_effects_set", "ground_marks_set", "debris_budget_set",
    ];

    private const string LiveScriptFields = "script_field_set";
    private const string LiveMaterial = "material_asset_write";

    private Operation[] PlayTools() =>
    [
        Link("play_status", "Read whether the editor that has this project open plays the game: the running scenes, the frame, the time scale, the camera and how many changes wait to be kept.", true, []),
        Link("play_control", "Start, stop, pause, resume or step the game in the open editor. Start waits until the game runs, and a step until its frame is done.", false,
        [
            Value("action", "start, stop, pause, resume, step (one frame of 1/60 s) or step_fixed (one step of physics and FixedUpdate). A step pauses first.", false),
            new Parameter("timeScale", "number", "How fast game time runs: 1 is normal, 0.25 slow motion, 0 stands still.", false),
            Flag("freeCamera", "Show the App view through a camera of the editor in place of the game's.", false),
            Vector("cameraPosition", "World position of the free camera.", false), Vector("cameraTarget", "World point the free camera looks at.", false),
        ]),
        Link("play_inspect", "Read the running scene: every node with its ID, spawned ones included, or with nodeId the values of one node as they are now, script fields too.", true,
            [LiveScene(), Value("nodeId", "Node UUID.", false)]),
        Link("play_set", $"Change the running game at once, without touching the scene file. The change is tracked for play_changes. Runs one of these commands on the running scene: "
            + $"{string.Join(", ", LiveOperations)}, {LiveScriptFields}, {LiveMaterial}.", false,
            [Value("command", "The command, such as component_set."), new Parameter("arguments", "object", "Its arguments without scene."), LiveScene()]),
        Link("play_changes", "List what the user or play_set changed in the game, during Play or after Stop while the editor asks what to keep. What the game changed by itself is not in it.", true, []),
        Link("play_apply", "Keep tracked changes. During Play it marks them to be written when Play stops; after Stop it writes them to the edited scene as one undo step and closes the question.", false,
        [
            new Parameter("ids", "array", "IDs from play_changes. Omit for all; an empty list keeps none.", false, ElementType: "integer"),
            Flag("save", "After Stop, also save the scenes.", false),
        ]),
    ];

    private static Parameter LiveScene() => Value("scene", "A running scene. Defaults to the one the editor shows.", false);

    private Operation Link(string name, string description, bool readOnly, Parameter[] parameters) =>
        Async(name, description, readOnly, async (arguments, token) => await PlayLink.Send(project.PathOnDisk, name, arguments, token), parameters);

    /// <summary>The nodes a call names, or none for one that changes the settings of the scene.</summary>
    public static Guid[] LiveTargets(JsonElement arguments) => arguments.TryGetProperty("nodeId", out var id) && id.ValueKind == JsonValueKind.String ? [arguments.Id("nodeId")]
        : [.. (arguments.Strings("nodeIds") ?? []).Select(Guid.Parse).Distinct()];

    public static bool IsLiveMaterial(string command) => command == LiveMaterial;

    /// <summary>Runs an operation on a scene in memory, for the editor's Play.</summary>
    public object EditLive(string command, Scene scene, JsonElement arguments, Dictionary<string, ScriptField[]> fields)
    {
        if (command != LiveScriptFields && !LiveOperations.Contains(command))
            throw new ArgumentException($"'{command}' does not work on a running game. Use {string.Join(", ", LiveOperations)}, {LiveScriptFields} or {LiveMaterial}.");
        var operation = Catalog.First(entry => entry.Schema.Name == command);
        CheckArguments(operation, arguments, implied: "scene");
        return command == LiveScriptFields ? SetScriptFields(scene, arguments, fields) : operation.Edit!(scene, arguments);
    }

    /// <summary>The settings of a material with those of a <see cref="LiveMaterial"/> call over them.</summary>
    public static JsonObject PatchMaterial(JsonObject current, JsonElement arguments)
    {
        if (!arguments.TryGetProperty("settings", out var settings) || settings.ValueKind != JsonValueKind.Object) throw new ArgumentException("Missing argument 'settings'.");
        var result = current.DeepClone().AsObject();
        foreach (var setting in settings.EnumerateObject())
        {
            if (!ProjectAssets.MaterialFields.ContainsKey(setting.Name)) throw new ArgumentException($"A running material has no setting '{setting.Name}'.");
            PlayChanges.SetMaterial(result, setting.Name, JsonNode.Parse(setting.Value.GetRawText()));
        }
        return result;
    }
}
