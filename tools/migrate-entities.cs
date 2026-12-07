// Turns the scene-level camera, sun and light lists of format version 2 into nodes with components and raises scene
// files to version 3: "camera" becomes a "Main Camera" node with a main Camera component, the sun in "lighting" becomes
// a "Sun" node with a Directional light, and "pointLights", "spotLights" and "rectLights" become "Point light N",
// "Spot light N" and "Area light N" nodes. Positions and directions move into the node transforms; colours, ranges,
// angles, shadows and cookies stay in the component settings, so the scene renders the same. Rewrites *.scene.json
// under each folder given, skipping bin, obj and artifacts folders. Version 3 files are left alone, so running it
// twice changes nothing the second time.
//
//   dotnet run tools/migrate-entities.cs -- <folder> [<folder> ...]
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: dotnet run tools/migrate-entities.cs -- <folder> [<folder> ...]");
    return 1;
}

var write = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.Default };
string[] skipped = ["bin", "obj", "artifacts", ".git", ".claude"];
var files = 0;
var created = 0;
foreach (var folder in args)
{
    foreach (var path in Directory.EnumerateFiles(folder, "*.scene.json", SearchOption.AllDirectories))
    {
        var relative = Path.GetRelativePath(folder, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (relative.Any(part => skipped.Contains(part, StringComparer.OrdinalIgnoreCase))) continue;

        var text = File.ReadAllText(path);
        var document = JsonNode.Parse(text)!.AsObject();
        if (document["version"] is not JsonValue version || version.GetValue<int>() != 2 || document["root"] is not JsonObject root)
            continue;

        // The old lights and camera were in world space and become children of the root, so the root must not move them.
        if (root["position"] is JsonObject p && Vec(p) != Vector3.Zero
            || root["rotation"] is JsonObject r && new Quaternion(Number(r["x"]), Number(r["y"]), Number(r["z"]), Number(r["w"])) != Quaternion.Identity
            || root["scale"] is JsonObject s && Vec(s) != Vector3.One)
            throw new InvalidDataException($"{path}: the root node has a transform; reset it before migrating.");
        var nodes = Migrate(document);
        var children = root["children"] as JsonArray ?? [];
        root["children"] = children;
        foreach (var node in nodes) children.Add((JsonNode)node);
        document["version"] = 3;

        var output = document.ToJsonString(write);
        if (text.Contains("\r\n")) output = output.ReplaceLineEndings("\r\n");
        if (text.EndsWith('\n')) output += text.EndsWith("\r\n") ? "\r\n" : "\n";
        File.WriteAllText(path, output);
        files++;
        created += nodes.Count;
        Console.WriteLine($"{path}: {string.Join(", ", nodes.Select(node => (string)node["name"]!))}");
    }
}
Console.WriteLine($"Created {created} node(s) in {files} file(s).");
return 0;

static List<JsonObject> Migrate(JsonObject document)
{
    List<JsonObject> nodes = [];
    if (Take(document, "camera") is JsonObject camera)
    {
        var viewport = camera["viewport"] as JsonObject;
        nodes.Add(Node("Main Camera", Vec(camera["position"]),
            Quaternion.CreateFromYawPitchRoll(-Number(camera["yaw"]), Number(camera["pitch"]), 0), "camera", new JsonObject
            {
                ["main"] = true,
                ["projection"] = (int)Number(camera["projection"], 0),
                ["fieldOfView"] = Number(camera["fieldOfView"]),
                ["orthographicSize"] = Number(camera["orthographicSize"], 5),
                ["near"] = Number(camera["near"]),
                ["far"] = Number(camera["far"]),
                ["viewport"] = new JsonObject
                {
                    ["x"] = Number(viewport?["x"], 0), ["y"] = Number(viewport?["y"], 0),
                    ["z"] = Number(viewport?["width"], 1), ["w"] = Number(viewport?["height"], 1),
                },
                ["layerMask"] = uint.MaxValue,
                ["order"] = 0,
                ["outputWidth"] = 0,
                ["outputHeight"] = 0,
            }));
    }
    if (document["lighting"] is JsonObject lighting)
    {
        var direction = Take(lighting, "sunDirection");
        var color = Take(lighting, "sunColor");
        if (direction is not null || color is not null)
        {
            var sun = color is null ? new Vector3(1f, 0.95f, 0.85f) * 4.5f : Vec(color);
            var dark = sun == Vector3.Zero;
            nodes.Add(Node("Sun", Vector3.Zero, LookRotation(direction is null ? new Vector3(-0.7f, -1f, 0.35f) : Vec(direction)),
                "directionalLight", new JsonObject { ["color"] = Json(dark ? Vector3.One : sun), ["intensity"] = dark ? 0 : 1 }));
        }
    }
    var index = 0;
    foreach (var light in Lights(document, "pointLights"))
    {
        var settings = new JsonObject
        {
            ["color"] = Json(Vec(light["color"])), ["intensity"] = 1, ["range"] = Number(light["range"]),
            ["castShadows"] = light["castShadows"]?.GetValue<bool>() ?? false,
            ["shadowResolution"] = (int)Number(light["shadowResolution"], 0),
            ["shadowBias"] = Number(light["shadowBias"], 1),
        };
        if (light["cookie"] is JsonValue cookie) settings["cookie"] = cookie.DeepClone();
        nodes.Add(Node($"Point light {++index}", Vec(light["position"]), Quaternion.Identity, "pointLight", settings));
    }
    index = 0;
    foreach (var light in Lights(document, "spotLights"))
    {
        var settings = new JsonObject
        {
            ["color"] = Json(Vec(light["color"])), ["intensity"] = 1, ["range"] = Number(light["range"]),
            ["innerAngle"] = Number(light["innerAngle"]), ["outerAngle"] = Number(light["outerAngle"]),
        };
        if (light["cookie"] is JsonValue cookie) settings["cookie"] = cookie.DeepClone();
        nodes.Add(Node($"Spot light {++index}", Vec(light["position"]), LookRotation(Vec(light["direction"])), "spotLight", settings));
    }
    index = 0;
    foreach (var light in Lights(document, "rectLights"))
    {
        var right = Vec(light["right"]);
        var up = Vec(light["up"]);
        // The width runs along local -X and the height along local +Y, so the light faces local -Z like the others.
        var x = -Vector3.Normalize(right);
        var y = Vector3.Normalize(up - Vector3.Dot(up, x) * x);
        var settings = new JsonObject
        {
            ["color"] = Json(Vec(light["color"])), ["intensity"] = Number(light["intensity"], 1), ["range"] = Number(light["range"]),
            ["size"] = new JsonObject { ["x"] = 2 * right.Length(), ["y"] = 2 * up.Length() },
            ["twoSided"] = light["twoSided"]?.GetValue<bool>() ?? false,
        };
        if (light["image"] is JsonValue image) settings["image"] = image.DeepClone();
        nodes.Add(Node($"Area light {++index}", Vec(light["position"]), Basis(x, y), "areaLight", settings));
    }
    return nodes;
}

static IEnumerable<JsonObject> Lights(JsonObject document, string name) =>
    Take(document, name) is JsonArray lights ? lights.OfType<JsonObject>() : [];

static JsonObject Node(string name, Vector3 position, Quaternion rotation, string component, JsonObject settings) => new()
{
    ["name"] = name,
    ["id"] = Guid.NewGuid().ToString(),
    ["components"] = new JsonObject { [component] = settings },
    ["visible"] = true,
    ["position"] = Json(position),
    ["rotation"] = new JsonObject { ["x"] = rotation.X, ["y"] = rotation.Y, ["z"] = rotation.Z, ["w"] = rotation.W },
    ["scale"] = Json(Vector3.One),
    ["children"] = new JsonArray(),
};

// Matches Transform.LookRotation in the engine: local -Z along the direction, local +Y as close to world up as it can.
static Quaternion LookRotation(Vector3 forward)
{
    var z = -Vector3.Normalize(forward);
    var reference = MathF.Abs(Vector3.Dot(Vector3.UnitY, z)) > 0.9999f ? -Vector3.UnitZ : Vector3.UnitY;
    var x = Vector3.Normalize(Vector3.Cross(reference, z));
    return Basis(x, Vector3.Cross(z, x));
}

static Quaternion Basis(Vector3 x, Vector3 y)
{
    var z = Vector3.Cross(x, y);
    return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
}

static JsonNode? Take(JsonObject value, string name) => value.Remove(name, out var taken) ? taken : null;

static float Number(JsonNode? value, float fallback = float.NaN) =>
    value is null ? (float.IsNaN(fallback) ? throw new InvalidDataException("A required number is missing.") : fallback)
        : value.GetValue<float>();

static Vector3 Vec(JsonNode? value) => new(Number(value?["x"]), Number(value?["y"]), Number(value?["z"]));

static JsonObject Json(Vector3 value) => new() { ["x"] = value.X, ["y"] = value.Y, ["z"] = value.Z };
