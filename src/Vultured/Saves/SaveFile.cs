using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured;

/// <summary>What a slot holds, without its data. <see cref="Error"/> says why a slot cannot be loaded.</summary>
public sealed record SaveInfo(string Slot)
{
    /// <summary>The text the game gave the save, such as a chapter name.</summary>
    public string? Title { get; init; }
    public DateTimeOffset SavedAt { get; init; }
    /// <summary>Time played up to the save, counted over every session that continued from it.</summary>
    public TimeSpan PlayTime { get; init; }
    /// <summary>The active scene; null in a host without a scene catalog.</summary>
    public string? Scene { get; init; }
    /// <summary>The <see cref="SaveGames.Version"/> of the game that wrote it.</summary>
    public int Version { get; init; }
    /// <summary>The image file the game passed to <see cref="SaveGames.Save"/>.</summary>
    public byte[]? Thumbnail { get; init; }
    public string? Error { get; init; }
}

/// <summary>State a behaviour on a Saveable node keeps outside its fields, such as private counters and inventories.</summary>
public interface ISaveable
{
    /// <summary>Writes the state to the behaviour's own empty section.</summary>
    void WriteState(SaveSection state);

    /// <summary>
    /// Takes back what <see cref="WriteState"/> wrote. It runs after Start of every script in the scene, once all saved
    /// transforms, bodies and script fields are back.
    /// </summary>
    void ReadState(SaveSection state);
}

/// <summary>An older save on its way to the current <see cref="SaveGames.Version"/>. The file changes only when the game saves again.</summary>
public sealed class SaveMigration
{
    private readonly SaveFile _file;

    internal SaveMigration(SaveFile file) => _file = file;

    /// <summary>The version that wrote the save.</summary>
    public int Version => _file.Info.Version;
    public SaveSection Data => _file.Data;

    /// <summary>Points the save at a scene that was renamed since.</summary>
    public void RenameScene(string from, string to)
    {
        foreach (var scene in _file.Scenes)
            if (scene.Name == from) scene.Name = to;
    }
}

/// <summary>A behaviour's saved values. Several of one type on a node keep their order.</summary>
internal sealed record SavedScript(string Type, JsonObject? Fields, JsonObject? State);

internal readonly record struct SavedPose(Vector3 Position, Quaternion Rotation, Vector3 Scale);

internal readonly record struct SavedMotion(Vector3 Linear, Vector3 Angular);

/// <summary>What makes a prefab instance again.</summary>
/// <param name="Prefab">Its key in <see cref="PrefabService"/>.</param>
/// <param name="Parent">The ID of the node it was under; null for the scene's root.</param>
/// <param name="Nodes">The IDs of its nodes, in the prefab's order. The first is the root's.</param>
internal sealed record SavedSpawn(string Prefab, Guid? Parent, Guid[] Nodes);

/// <summary>The saved state of one node.</summary>
internal sealed record SavedNode(Guid Id, string Name)
{
    /// <summary>Set on the root of a prefab instance, which the scene file does not hold.</summary>
    public SavedSpawn? Spawn { get; init; }
    public SavedPose? Pose { get; init; }
    public bool? Visible { get; init; }
    public SavedMotion? Motion { get; init; }
    /// <summary>What <see cref="Breakable"/> wrote; empty for one that is whole.</summary>
    public JsonObject? Breakage { get; init; }
    /// <summary>What <see cref="CharacterRagdoll"/> wrote; empty for one that did not lie.</summary>
    public JsonObject? Ragdoll { get; init; }
    /// <summary>What the node's <see cref="Logic.LogicRunner"/>s wrote.</summary>
    public JsonObject? Logic { get; init; }
    public SavedScript[] Scripts { get; init; } = [];
}

internal sealed class SavedScene(string? name, SavedNode[] nodes, Guid[] removed)
{
    public string? Name { get; set; } = name;
    public SavedNode[] Nodes { get; } = nodes;
    /// <summary>The nodes with a Saveable component that the game had destroyed.</summary>
    public Guid[] Removed { get; } = removed;
    /// <summary>It holds every node, so those it does not have were gone.</summary>
    public bool Complete { get; init; }
    /// <summary>What <see cref="SceneGroundMarks.Save"/> wrote, or null for smooth ground.</summary>
    public byte[]? GroundMarks { get; init; }
    private GroundMarkFile.Contents? _marks;

    /// <summary>Unpacks the ground marks, which a list of the slots does not need.</summary>
    /// <exception cref="InvalidDataException">They are damaged.</exception>
    public void Unpack() => _marks ??= GroundMarks is { } packed ? GroundMarkFile.Read(packed) : null;

    /// <summary>The ground marks for a scene, which changes them from then on.</summary>
    public GroundMarkFile.Contents? TakeGroundMarks()
    {
        Unpack();
        var marks = _marks;
        _marks = null;
        return marks;
    }
}

/// <summary>A save slot in memory. The first scene is the active one, the others were loaded additively.</summary>
internal sealed record SaveFile(SaveInfo Info, SaveSection Data, SavedScene[] Scenes)
{
    /// <summary>The layout of the file itself, apart from the game's own version.</summary>
    private const int Format = 1;

    public string Write()
    {
        var file = new JsonObject
        {
            ["format"] = Format,
            ["version"] = Info.Version,
            ["slot"] = Info.Slot,
            ["savedAt"] = Info.SavedAt.ToString("O", CultureInfo.InvariantCulture),
            ["playTime"] = Info.PlayTime.TotalSeconds,
        };
        if (Info.Title is { } title) file["title"] = title;
        if (Info.Thumbnail is { } thumbnail) file["thumbnail"] = Convert.ToBase64String(thumbnail);
        file["data"] = Data.Json.DeepClone();
        file["scenes"] = new JsonArray([.. Scenes.Select(scene =>
        {
            var json = new JsonObject
            {
                ["name"] = scene.Name,
                ["nodes"] = new JsonArray([.. scene.Nodes.Select(node =>
                {
                    try { return Write(node); }
                    catch (ArgumentException error) { throw new InvalidOperationException($"Node '{node.Name}' cannot be saved: {error.Message}", error); }
                })]),
                ["removed"] = Ids(scene.Removed),
            };
            if (scene.Complete) json["complete"] = true;
            if (scene.GroundMarks is { } marks) json["groundMarks"] = Convert.ToBase64String(marks);
            return json;
        })]);
        return file.ToJsonString();
    }

    private static JsonNode Write(SavedNode node)
    {
        var json = new JsonObject { ["id"] = node.Id.ToString(), ["name"] = node.Name };
        if (node.Spawn is { } spawn)
        {
            var origin = new JsonObject { ["prefab"] = spawn.Prefab, ["nodes"] = Ids(spawn.Nodes) };
            if (spawn.Parent is { } parent) origin["parent"] = parent.ToString();
            json["spawn"] = origin;
        }
        if (node.Pose is { } pose)
        {
            json["position"] = ScriptValue.Write(ScriptFieldKind.Vector3, pose.Position);
            json["rotation"] = ScriptValue.Write(ScriptFieldKind.Rotation, pose.Rotation);
            json["scale"] = ScriptValue.Write(ScriptFieldKind.Vector3, pose.Scale);
        }
        if (node.Visible is { } visible) json["visible"] = visible;
        if (node.Motion is { } motion)
        {
            json["linearVelocity"] = ScriptValue.Write(ScriptFieldKind.Vector3, motion.Linear);
            json["angularVelocity"] = ScriptValue.Write(ScriptFieldKind.Vector3, motion.Angular);
        }
        if (node.Breakage is { } breakage) json["breakage"] = breakage;
        if (node.Ragdoll is { } ragdoll) json["ragdoll"] = ragdoll;
        if (node.Logic is { } logic) json["logic"] = logic;
        if (node.Scripts.Length > 0)
            json["scripts"] = new JsonArray([.. node.Scripts.Select(script =>
            {
                var item = new JsonObject { ["type"] = script.Type };
                if (script.Fields is { } fields) item["fields"] = fields;
                if (script.State is { } state) item["state"] = state;
                return item;
            })]);
        return json;
    }

    private static JsonArray Ids(Guid[] ids) => new([.. ids.Select(id => (JsonNode)id.ToString())]);

    /// <summary>
    /// Checks the whole file, so state never applies halfway because of a broken value further down. Only the ground marks wait
    /// for <see cref="SavedScene.Unpack"/>, before a load.
    /// </summary>
    /// <exception cref="InvalidDataException">The text is not a save, or a newer Vultured wrote it.</exception>
    public static SaveFile Read(string text)
    {
        try
        {
            var file = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("The file is not a save.");
            var format = Value<int>(ScriptFieldKind.Integer, file["format"]);
            if (format > Format) throw new InvalidDataException("A newer version of Vultured wrote this save.");
            var scenes = Items(file["scenes"]).Select(scene => new SavedScene((string?)scene["name"], [.. Items(scene["nodes"]).Select(ReadNode)],
                scene["removed"] is { } removed ? ReadIds(removed) : [])
            {
                Complete = (bool?)scene["complete"] ?? false,
                GroundMarks = (string?)scene["groundMarks"] is { } marks ? Convert.FromBase64String(marks) : null,
            }).ToArray();
            if (scenes.Length == 0) throw new InvalidDataException("The save has no scene.");
            var info = new SaveInfo(Value<string>(ScriptFieldKind.Text, file["slot"]))
            {
                Title = (string?)file["title"],
                SavedAt = DateTimeOffset.ParseExact(Value<string>(ScriptFieldKind.Text, file["savedAt"]), "O", CultureInfo.InvariantCulture),
                PlayTime = TimeSpan.FromSeconds(Value<double>(ScriptFieldKind.Double, file["playTime"])),
                Scene = scenes[0].Name,
                Version = Value<int>(ScriptFieldKind.Integer, file["version"]),
                Thumbnail = (string?)file["thumbnail"] is { } image ? Convert.FromBase64String(image) : null,
            };
            return new(info, new(Object(file["data"])), scenes);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or FormatException or InvalidOperationException or OverflowException)
        {
            throw new InvalidDataException($"The save is damaged: {error.Message}", error);
        }
    }

    private static SavedNode ReadNode(JsonObject node) => new(Value<Guid>(ScriptFieldKind.Node, node["id"]), (string?)node["name"] ?? "")
    {
        Spawn = Optional(node["spawn"]) is { } spawn ? ReadSpawn(spawn) : null,
        Pose = node.ContainsKey("position") ? new(Value<Vector3>(ScriptFieldKind.Vector3, node["position"]),
            Value<Quaternion>(ScriptFieldKind.Rotation, node["rotation"]), Value<Vector3>(ScriptFieldKind.Vector3, node["scale"])) : null,
        Visible = node.ContainsKey("visible") ? Value<bool>(ScriptFieldKind.Boolean, node["visible"]) : null,
        Motion = node.ContainsKey("linearVelocity") ? new(Value<Vector3>(ScriptFieldKind.Vector3, node["linearVelocity"]),
            Value<Vector3>(ScriptFieldKind.Vector3, node["angularVelocity"])) : null,
        Breakage = Optional(node["breakage"]),
        Ragdoll = Optional(node["ragdoll"]),
        Logic = Optional(node["logic"]),
        Scripts = node["scripts"] is { } scripts ? [.. Items(scripts).Select(script => new SavedScript(
            Value<string>(ScriptFieldKind.Text, script["type"]), Optional(script["fields"]), Optional(script["state"])))] : [],
    };

    private static SavedSpawn ReadSpawn(JsonObject spawn)
    {
        var nodes = ReadIds(spawn["nodes"]);
        return new(Value<string>(ScriptFieldKind.Text, spawn["prefab"]), spawn["parent"] is { } parent ? Value<Guid>(ScriptFieldKind.Node, parent) : null,
            nodes.Length > 0 ? nodes : throw new ArgumentException("a spawned prefab has no nodes"));
    }

    private static Guid[] ReadIds(JsonNode? json) => [.. (json as JsonArray ?? throw new ArgumentException("a list is missing"))
        .Select(id => Value<Guid>(ScriptFieldKind.Node, id))];

    private static T Value<T>(ScriptFieldKind kind, JsonNode? json) => (T)ScriptValue.Read(kind, json);

    private static JsonObject Object(JsonNode? json) => json as JsonObject ?? throw new ArgumentException("a section is missing");

    private static JsonObject? Optional(JsonNode? json) => json is null ? null : Object(json);

    private static IEnumerable<JsonObject> Items(JsonNode? json) => (json as JsonArray ?? throw new ArgumentException("a list is missing")).Select(Object);
}
