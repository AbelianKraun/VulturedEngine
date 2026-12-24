using System.Globalization;
using System.Numerics;

namespace Vultured;

internal static class ObjImporter
{
    private readonly record struct Corner(int Position, int Uv, int Normal);
    private sealed record Face(Corner[] Corners, string Group, string Material, string Smoothing);

    public static IEnumerable<string> Dependencies(string path)
    {
        foreach (var library in Libraries(path))
        {
            yield return library;
            foreach (var (command, value) in Lines(library))
                if (command == "map_Kd") yield return SourceFile.Relative(library, value);
        }
    }

    /// <param name="missing">Called with each material library or image that is not there. Null fails instead.</param>
    public static ImportedModel Read(string path, Action<string>? missing = null)
    {
        var positions = new List<Vector3>();
        var colors = new List<Vector4>();
        var uvs = new List<Vector2>();
        var normals = new List<Vector3>();
        var faces = new List<Face>();
        string group = Path.GetFileNameWithoutExtension(path), material = "", smoothing = "";
        foreach (var (command, value) in Lines(path))
        {
            switch (command)
            {
                case "v":
                    positions.Add(Vector(value));
                    // Sculpting tools write a color after the position.
                    var words = Words(value);
                    colors.Add(words.Length >= 6 ? new(Number(words, 3), Number(words, 4), Number(words, 5), 1) : Vector4.One);
                    break;
                case "vt":
                    var uv = Words(value);
                    uvs.Add(new(Number(uv, 0), 1 - (uv.Length > 1 ? Number(uv, 1) : 0)));
                    break;
                case "vn":
                    normals.Add(Unit(Vector(value)));
                    break;
                case "o":
                case "g":
                    group = value;
                    break;
                case "s":
                    smoothing = value is "off" or "0" ? "" : value;
                    break;
                case "usemtl":
                    material = value;
                    break;
                case "f":
                    var corners = Words(value).Select(ParseCorner).ToArray();
                    if (corners.Length < 3) throw new InvalidDataException("An OBJ face needs at least three corners.");
                    faces.Add(new(corners, group, material, smoothing));
                    break;
            }
        }

        if (faces.Count == 0) throw new InvalidDataException("OBJ contains no polygon faces.");
        var images = new List<ImportedImage>();
        var materials = new List<ImportedMaterial>();
        var materialIds = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var library in Libraries(path))
            if (missing is null || File.Exists(library)) ReadMaterials(library, images, materials, materialIds, missing);
            else missing(Path.GetFileName(library));

        var polygons = faces.Select(face => Triangulate(face.Corners.Select(c => positions[c.Position]).ToArray())).ToArray();
        var smoothed = new Dictionary<(int Position, string Group), Vector3>();
        for (var i = 0; i < faces.Count; i++)
        {
            var face = faces[i];
            if (face.Smoothing.Length == 0) continue;
            foreach (var position in face.Corners.Select(corner => corner.Position).Distinct())
            {
                var key = (position, face.Smoothing);
                smoothed[key] = smoothed.GetValueOrDefault(key) + polygons[i].Normal;
            }
        }

        var meshes = faces.Select((face, index) => (Face: face, Index: index)).GroupBy(item => item.Face.Group)
            .Select(group => new ImportedMesh(group.Key, group.GroupBy(item => item.Face.Material).Select(part =>
            {
                var data = new MeshData();
                foreach (var (face, index) in part)
                {
                    var (normal, triangles) = polygons[index];
                    var first = (uint)data.Vertices.Count;
                    foreach (var corner in face.Corners)
                    {
                        var vertexNormal = corner.Normal >= 0 ? normals[corner.Normal]
                            : Unit(face.Smoothing.Length == 0 ? normal : smoothed[(corner.Position, face.Smoothing)]);
                        data.Vertices.Add(new Vertex(positions[corner.Position], vertexNormal,
                            corner.Uv >= 0 ? uvs[corner.Uv] : Vector2.Zero, Vector4.Zero) { Color = colors[corner.Position] });
                    }
                    data.Indices.AddRange(triangles.Select(corner => first + corner));
                }
                data.ComputeTangents();
                return new ImportedPrimitive(data, materialIds.GetValueOrDefault(part.Key, -1));
            }).ToArray())).ToArray();
        var nodes = meshes.Select((mesh, i) => new ImportedNode(mesh.Name, Vector3.Zero, Quaternion.Identity,
            Vector3.One, -1, [], i, -1)).ToArray();
        return new ImportedModel(Path.GetFileNameWithoutExtension(path), nodes, Enumerable.Range(0, nodes.Length).ToArray(),
            meshes, materials, images, [], []);

        Corner ParseCorner(string value)
        {
            var fields = value.Split('/');
            if (fields.Length > 3) throw new InvalidDataException($"Invalid OBJ face corner '{value}'.");
            return new(Index(fields[0], positions.Count),
                fields.Length > 1 && fields[1].Length > 0 ? Index(fields[1], uvs.Count) : -1,
                fields.Length > 2 && fields[2].Length > 0 ? Index(fields[2], normals.Count) : -1);
        }
    }

    private static (Vector3 Normal, List<uint> Triangles) Triangulate(Vector3[] points)
    {
        var normal = Vector3.Zero;
        for (var i = 1; i + 1 < points.Length; i++)
            normal += Vector3.Cross(points[i] - points[0], points[i + 1] - points[0]);
        if (normal.LengthSquared() <= 0) throw new InvalidDataException("Degenerate OBJ polygon.");
        var axis = Vector3.Abs(normal);
        Vector2 Project(Vector3 point) => axis.X >= axis.Y && axis.X >= axis.Z ? new(point.Y, point.Z)
            : axis.Y >= axis.Z ? new(point.Z, point.X) : new(point.X, point.Y);
        var sign = MathF.Sign(axis.X >= axis.Y && axis.X >= axis.Z ? normal.X : axis.Y >= axis.Z ? normal.Y : normal.Z);
        var projected = points.Select(Project).ToArray();
        var remaining = Enumerable.Range(0, points.Length).ToList();
        var triangles = new List<uint>((points.Length - 2) * 3);
        while (remaining.Count > 3)
        {
            var ear = -1;
            for (var i = 0; i < remaining.Count; i++)
            {
                var a = remaining[(i + remaining.Count - 1) % remaining.Count];
                var b = remaining[i];
                var c = remaining[(i + 1) % remaining.Count];
                if (Turn(a, b, c) <= 0) continue;
                if (remaining.Any(p => p != a && p != b && p != c &&
                    Turn(a, b, p) >= 0 && Turn(b, c, p) >= 0 && Turn(c, a, p) >= 0))
                    continue;
                triangles.AddRange([(uint)a, (uint)b, (uint)c]);
                ear = i;
                break;
            }
            if (ear < 0) throw new InvalidDataException("OBJ face is not a simple polygon.");
            remaining.RemoveAt(ear);
        }
        triangles.AddRange(remaining.Select(index => (uint)index));
        return (normal, triangles);

        float Turn(int a, int b, int c)
        {
            var ab = projected[b] - projected[a];
            var ac = projected[c] - projected[a];
            return sign * (ab.X * ac.Y - ab.Y * ac.X);
        }
    }

    private static void ReadMaterials(string library, List<ImportedImage> images, List<ImportedMaterial> materials,
        Dictionary<string, int> ids, Action<string>? missing)
    {
        string? name = null;
        var color = Vector4.One;
        var roughness = 1f;
        var image = -1;
        foreach (var (command, value) in Lines(library))
        {
            switch (command)
            {
                case "newmtl":
                    Add();
                    (name, color, roughness, image) = (value, Vector4.One, 1f, -1);
                    break;
                case "Kd":
                    color = new Vector4(Vector(value), color.W);
                    break;
                case "d":
                case "Tr":
                    var alpha = Number(Words(value), 0);
                    color.W = Math.Clamp(command == "Tr" ? 1 - alpha : alpha, 0, 1);
                    break;
                case "Ns":
                    roughness = MathF.Sqrt(2 / (2 + Math.Max(0, Number(Words(value), 0))));
                    break;
                case "map_Kd":
                    var file = SourceFile.Relative(library, value);
                    if (missing is not null && !File.Exists(file))
                    {
                        missing(value);
                        break;
                    }
                    image = images.Count;
                    images.Add(new(Path.GetFileName(file), File.ReadAllBytes(file)));
                    break;
            }
        }
        Add();

        void Add()
        {
            if (name is null) return;
            ids[name] = materials.Count;
            materials.Add(new(name, color, image, -1, -1, -1, -1, 0, roughness, null, null,
                color.W < 1 ? AlphaMode.Blend : AlphaMode.Opaque, 0.5f));
        }
    }

    private static IEnumerable<string> Libraries(string path) => Lines(path).Where(line => line.Command == "mtllib")
        .SelectMany(line => Words(line.Value)).Select(reference => SourceFile.Relative(path, reference)).Distinct();

    private static IEnumerable<(string Command, string Value)> Lines(string path)
    {
        var pending = "";
        foreach (var raw in File.ReadLines(path))
        {
            var line = pending + raw.Split('#', 2)[0].Trim();
            if (line.EndsWith((char)92))
            {
                pending = line[..^1] + " ";
                continue;
            }
            pending = "";
            if (line.Length == 0) continue;
            var end = line.IndexOfAny([' ', (char)9]);
            yield return end < 0 ? (line, "") : (line[..end], line[(end + 1)..].Trim());
        }
    }

    private static string[] Words(string value) => value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static Vector3 Vector(string value)
    {
        var words = Words(value);
        return new(Number(words, 0), Number(words, 1), Number(words, 2));
    }

    private static Vector3 Unit(Vector3 value) => value.LengthSquared() > 0 ? Vector3.Normalize(value) : Vector3.UnitY;

    private static float Number(string[] words, int index) =>
        index < words.Length && float.TryParse(words[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
        && float.IsFinite(value) ? value : throw new InvalidDataException("Invalid OBJ or MTL number.");

    private static int Index(string token, int count)
    {
        if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) || index == 0)
            throw new InvalidDataException($"Invalid OBJ index '{token}'.");
        var resolved = index > 0 ? index - 1 : count + index;
        return (uint)resolved < (uint)count ? resolved : throw new InvalidDataException($"OBJ index '{token}' is out of range.");
    }
}
