// Moves node-level "meshKey", "materialKey" and "rayMask" into "components.meshRenderer" and raises scene files to
// format version 2. Rewrites *.scene.json and *.prefab.json under each folder given, including prefab baselines
// embedded in scenes, and skips bin, obj and artifacts folders. Running it twice changes nothing the second time.
//
//   dotnet run tools/migrate-mesh-renderer.cs -- <folder> [<folder> ...]
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: dotnet run tools/migrate-mesh-renderer.cs -- <folder> [<folder> ...]");
    return 1;
}

var write = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.Default };
string[] skipped = ["bin", "obj", "artifacts", ".git", ".claude"];
var files = 0;
var nodes = 0;
foreach (var folder in args)
{
    foreach (var path in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories))
    {
        if (!path.EndsWith(".scene.json", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase))
            continue;
        var relative = Path.GetRelativePath(folder, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (relative.Any(part => skipped.Contains(part, StringComparer.OrdinalIgnoreCase))) continue;

        var text = File.ReadAllText(path);
        var document = JsonNode.Parse(text)!.AsObject();
        var moved = Migrate(document);
        var versioned = document["root"] is JsonObject && document["version"] is JsonValue version && version.GetValue<int>() == 1;
        if (versioned) document["version"] = 2;
        if (moved == 0 && !versioned) continue;

        var output = document.ToJsonString(write);
        if (text.Contains("\r\n")) output = output.ReplaceLineEndings("\r\n");
        if (text.EndsWith('\n')) output += text.EndsWith("\r\n") ? "\r\n" : "\n";
        File.WriteAllText(path, output);
        files++;
        nodes += moved;
        Console.WriteLine($"{path}: {moved} node(s){(versioned ? ", version 2" : "")}");
    }
}
Console.WriteLine($"Migrated {nodes} node(s) in {files} file(s).");
return 0;

// Every object that carries the old node fields is a node: a scene node, a prefab root or a prefab baseline.
static int Migrate(JsonNode? node)
{
    var count = 0;
    if (node is JsonArray array)
        foreach (var item in array) count += Migrate(item);
    if (node is not JsonObject value) return count;

    foreach (var (_, child) in value.ToArray()) count += Migrate(child);
    var mesh = Take(value, "meshKey");
    var material = Take(value, "materialKey");
    var rayMask = Take(value, "rayMask");
    if (mesh is null && material is null && rayMask is null) return count;

    var renderer = new JsonObject();
    if (mesh is not null) renderer["mesh"] = mesh;
    if (material is not null) renderer["material"] = material;
    if (rayMask is not null) renderer["rayMask"] = rayMask;
    if (value["components"] is not JsonObject components)
    {
        components = new JsonObject();
        value.Insert(Math.Max(0, IndexAfter(value, "behaviours", "id", "name")), "components", components);
    }
    if (components.ContainsKey("meshRenderer"))
        throw new InvalidDataException($"Node '{value["name"]}' has both node-level mesh fields and a meshRenderer component.");
    components.Insert(IndexAfter(components, "bakeOccluder", "bakeStatic"), "meshRenderer", renderer);
    return count + 1;
}

static JsonNode? Take(JsonObject value, string name)
{
    if (!value.Remove(name, out var taken) || taken is null) return null;
    return taken;
}

// The position just after the last of the named properties present, or 0 when none is.
static int IndexAfter(JsonObject value, params string[] names)
{
    foreach (var name in names)
        if (value.IndexOf(name) is var index and >= 0) return index + 1;
    return 0;
}
