// Moves the water of scene format version 3 into the Water component and raises scene files to version 4: the scene's
// "ocean" becomes an "Ocean" node at its elevation with an Infinite Water whose waves are Ocean (same preset and wind),
// every "river" component becomes a Mesh-shaped Water with Flow waves (a river without a mesh drew a unit plane, so it
// becomes a 1 x 1 Rectangle), and a Ripple's "riverNode" becomes "waterNode". Prefabs (*.prefab.json) carry no version
// and get the same component changes. Rewrites files under each folder given, skipping bin, obj, artifacts, .git and
// .claude folders. Version 4 files are left alone and prefabs without river data are unchanged, so running it twice
// changes nothing the second time.
//
//   dotnet run tools/migrate-water.cs -- <folder> [<folder> ...]
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: dotnet run tools/migrate-water.cs -- <folder> [<folder> ...]");
    return 1;
}

const int WaterShapeRectangle = 1, WaterShapeMesh = 3, WaterShapeInfinite = 0;
const int WaterWavesOcean = 0, WaterWavesFlow = 1;
var write = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.Default };
string[] skipped = ["bin", "obj", "artifacts", ".git", ".claude"];
int files = 0, oceans = 0, rivers = 0, ripples = 0;
foreach (var folder in args)
{
    foreach (var path in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories))
    {
        var scene = path.EndsWith(".scene.json", StringComparison.OrdinalIgnoreCase);
        if (!scene && !path.EndsWith(".prefab.json", StringComparison.OrdinalIgnoreCase)) continue;
        var relative = Path.GetRelativePath(folder, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (relative.Any(part => skipped.Contains(part, StringComparer.OrdinalIgnoreCase))) continue;

        var text = File.ReadAllText(path);
        var document = JsonNode.Parse(text)!.AsObject();
        JsonObject? root;
        if (scene)
        {
            if (document["version"] is not JsonValue version || version.GetValue<int>() != 3) continue;
            root = document["root"] as JsonObject;
        }
        else root = document["root"] as JsonObject ?? document;

        var changes = new List<string>();
        if (root is not null) Visit(root);
        if (scene && Take(document, "ocean") is JsonObject ocean)
        {
            if (root is null) throw new InvalidDataException($"{path}: an ocean needs a root node to live under.");
            var children = root["children"] as JsonArray ?? [];
            root["children"] = children;
            children.Add((JsonNode)Ocean(ocean));
            oceans++;
            changes.Add("Ocean node");
        }
        if (scene) document["version"] = 4;
        else if (changes.Count == 0) continue;

        var output = document.ToJsonString(write);
        if (text.Contains("\r\n")) output = output.ReplaceLineEndings("\r\n");
        if (text.EndsWith('\n')) output += text.EndsWith("\r\n") ? "\r\n" : "\n";
        File.WriteAllText(path, output);
        files++;
        Console.WriteLine($"{path}: {(changes.Count == 0 ? "version 4" : string.Join(", ", changes))}");

        void Visit(JsonObject node)
        {
            if (node["components"] is JsonObject components)
            {
                if (Take(components, "river") is JsonObject river)
                {
                    var water = (JsonObject)river.DeepClone();
                    var hasMesh = components["meshRenderer"] is JsonObject;
                    water["shape"] = hasMesh ? WaterShapeMesh : WaterShapeRectangle;
                    water["size"] = new JsonObject { ["x"] = 1, ["y"] = 1 };
                    water["waves"] = WaterWavesFlow;
                    components["water"] = water;
                    rivers++;
                    changes.Add($"{(string?)node["name"]}: river -> water");
                }
                if (components["ripple"] is JsonObject ripple && Take(ripple, "riverNode") is { } target)
                {
                    ripple["waterNode"] = target;
                    ripples++;
                    changes.Add($"{(string?)node["name"]}: ripple target");
                }
            }
            if (node["children"] is JsonArray children)
                foreach (var child in children.OfType<JsonObject>()) Visit(child);
        }
    }
}
Console.WriteLine($"Rewrote {files} file(s): {oceans} ocean(s), {rivers} river(s), {ripples} ripple target(s).");
return 0;

static JsonObject Ocean(JsonObject ocean) => new()
{
    ["name"] = "Ocean",
    ["id"] = Guid.NewGuid().ToString(),
    ["components"] = new JsonObject
    {
        ["water"] = new JsonObject
        {
            ["shape"] = WaterShapeInfinite,
            // An infinite surface still needs a square for its ripples; 64 m covers the view around the camera.
            ["size"] = new JsonObject { ["x"] = 64, ["y"] = 64 },
            ["waves"] = WaterWavesOcean,
            ["preset"] = ocean["preset"]?.DeepClone() ?? 0,
            ["windSpeed"] = ocean["windSpeed"]?.DeepClone() ?? 14,
            ["windDirectionDegrees"] = ocean["windDirectionDegrees"]?.DeepClone() ?? 28,
        },
    },
    ["visible"] = true,
    ["position"] = new JsonObject { ["x"] = 0, ["y"] = ocean["elevation"]?.DeepClone() ?? 0, ["z"] = 0 },
    ["rotation"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["z"] = 0, ["w"] = 1 },
    ["scale"] = new JsonObject { ["x"] = 1, ["y"] = 1, ["z"] = 1 },
    ["children"] = new JsonArray(),
};

static JsonNode? Take(JsonObject value, string name) => value.Remove(name, out var taken) ? taken : null;
