using System.Numerics;

namespace Vultured;

/// <summary>What a stroke of the weight brush does.</summary>
public enum WeightBrush2D
{
    /// <summary>Gives the bone more of the vertices.</summary>
    Add,
    /// <summary>Gives the vertices back to their other bones.</summary>
    Subtract,
    /// <summary>Evens the weights out with those of the vertices around.</summary>
    Smooth,
}

/// <summary>
/// Makes the meshes of a <see cref="SpriteRigAsset"/> and their weights: what the editor's rig window does, for a script that
/// builds a rig. Each function returns a changed copy.
/// </summary>
public static class RigMeshes
{
    /// <summary>
    /// A mesh around the opaque pixels of a region, with vertices inside to bend at.
    /// </summary>
    /// <param name="region">A region of the texture's <see cref="Texture.Sprites"/>, or null for the whole texture.</param>
    /// <param name="spacing">Pixels between the vertices: smaller bends more smoothly and costs more.</param>
    /// <param name="padding">Pixels the mesh keeps from what is visible, so that soft edges stay whole.</param>
    /// <exception cref="ArgumentException">The texture has no such region, or the region has no visible pixels.</exception>
    /// <exception cref="InvalidOperationException">The pixels of the texture cannot be read.</exception>
    public static RigMesh2D FromTexture(Texture texture, string? region = null, float spacing = 16, int padding = 2)
    {
        ArgumentNullException.ThrowIfNull(texture);
        var mask = SpriteOutlines.Of(texture)?.Mask ?? throw new InvalidOperationException("The pixels of the texture cannot be read.");
        var sheet = texture.Sprites;
        if (string.IsNullOrEmpty(region)) return FromMask(mask, 0, 0, mask.Width, mask.Height, spacing, padding);
        var found = sheet?.Find(region) ?? throw new ArgumentException($"The texture has no region '{region}'.", nameof(region));
        // A web export may have reduced the texture; the mesh is measured in the imported pixels.
        var scale = new Vector2((float)sheet.Width / mask.Width, (float)sheet.Height / mask.Height);
        var mesh = FromMask(mask, (int)MathF.Round(found.X / scale.X), (int)MathF.Round(found.Y / scale.Y),
            Math.Max(1, (int)MathF.Round(found.Width / scale.X)), Math.Max(1, (int)MathF.Round(found.Height / scale.Y)), spacing / scale.X, padding);
        return scale == Vector2.One ? mesh : mesh with { Vertices = Array.ConvertAll(mesh.Vertices, vertex => vertex * scale) };
    }

    internal static RigMesh2D FromMask(AlphaMask mask, int left, int top, int width, int height, float spacing, int padding)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(padding);
        // With a margin around the region the outline is straightened outside of it, and cut at its edges afterwards.
        var (columns, rows) = (width + 2 * padding, height + 2 * padding);
        var solid = new byte[columns * rows];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            if (left + x < mask.Width && top + y < mask.Height && mask.Alpha[(top + y) * mask.Width + left + x] > 2)
                for (var row = -padding; row <= padding; row++)
                for (var column = -padding; column <= padding; column++)
                    if (row * row + column * column <= padding * padding) solid[(y + row + padding) * columns + x + column + padding] = 255;
        // Straightened by less than the padding, the outline never cuts into the picture.
        var loops = SpriteOutline.Trace(new(columns, rows, solid), 0, 0, columns, rows, 0.5f, padding * 0.75f);
        return FromOutline([.. loops.Select(loop => Cut(loop, new(padding), new(width, height))).Where(loop => loop.Length >= 3)], spacing);
    }

    /// <summary>The part of a closed outline inside a rectangle, one side after the other (Sutherland and Hodgman), from the rectangle's corner.</summary>
    private static Vector2[] Cut(Vector2[] loop, Vector2 min, Vector2 size)
    {
        var points = loop.Select(corner => corner - min).ToList();
        for (var side = 0; side < 4; side++)
        {
            var (axis, limit, sign) = (side & 1, side < 2 ? 0 : size[side & 1], side < 2 ? 1 : -1);
            var kept = new List<Vector2>();
            for (var index = 0; index < points.Count; index++)
            {
                var (from, to) = (points[index], points[(index + 1) % points.Count]);
                var (before, after) = ((from[axis] - limit) * sign, (to[axis] - limit) * sign);
                if (before >= 0) kept.Add(from);
                if (before * after < 0)
                {
                    var crossing = Vector2.Lerp(from, to, before / (before - after));
                    crossing[axis] = limit;
                    kept.Add(crossing);
                }
            }
            points = kept;
        }
        return [.. points.Where((point, index) => point != points[(index + 1) % points.Count])];
    }

    /// <summary>A mesh inside closed outlines, in pixels from the lower left corner of the region: counterclockwise around what is solid and clockwise around holes.</summary>
    /// <exception cref="ArgumentException">The outlines cover nothing, or the mesh would have too many vertices.</exception>
    public static RigMesh2D FromOutline(IReadOnlyList<Vector2[]> loops, float spacing = 16)
    {
        ArgumentNullException.ThrowIfNull(loops);
        if (!(spacing >= 1) || !float.IsFinite(spacing)) throw new ArgumentOutOfRangeException(nameof(spacing), "The spacing is at least a pixel.");
        var border = loops.Select(loop => Divide(loop, spacing)).ToArray();
        var all = border.SelectMany(loop => loop).ToArray();
        if (all.Length < 3) throw new ArgumentException("There is nothing visible to put a mesh on.", nameof(loops));
        var (min, max) = (all.Aggregate(Vector2.Min), all.Aggregate(Vector2.Max));
        var rise = spacing * 0.8660254f;
        if ((max.X - min.X) / spacing * ((max.Y - min.Y) / rise) > 4 * RigMesh2D.MaxVertices)
            throw new ArgumentException($"The mesh would have more than {RigMesh2D.MaxVertices} vertices. Use a larger spacing.", nameof(spacing));
        var inner = new List<Vector2>();
        for (var row = 0; min.Y + (row + 0.5f) * rise < max.Y; row++)
            for (var x = min.X + (row % 2 == 0 ? 0.25f : 0.75f) * spacing; x < max.X; x += spacing)
            {
                var point = new Vector2(x, min.Y + (row + 0.5f) * rise);
                if (RigTriangulation.Inside(border, point) && Clear(point)) inner.Add(point);
            }
        var (vertices, triangles) = RigTriangulation.Create(border, inner, RigMesh2D.MaxVertices);
        return new() { Vertices = vertices, Triangles = triangles };

        bool Clear(Vector2 point)
        {
            foreach (var loop in border)
                for (var index = 0; index < loop.Length; index++)
                    if (SpriteOutline.DistanceToSegment(point, loop[index], loop[(index + 1) % loop.Length]) < spacing * 0.45f) return false;
            return true;
        }

        static Vector2[] Divide(Vector2[] loop, float spacing)
        {
            var points = new List<Vector2>();
            for (var index = 0; index < loop.Length; index++)
            {
                var (from, to) = (loop[index], loop[(index + 1) % loop.Length]);
                var parts = Math.Max(1, (int)MathF.Round(Vector2.Distance(from, to) / spacing));
                for (var part = 0; part < parts; part++) points.Add(Vector2.Lerp(from, to, (float)part / parts));
            }
            return [.. points];
        }
    }

    /// <summary>A mesh over a whole rectangle of pixels, in even columns and rows.</summary>
    public static RigMesh2D Rectangle(float width, float height, int columns = 1, int rows = 1)
    {
        if (!(width > 0 && height > 0)) throw new ArgumentOutOfRangeException(nameof(width));
        if (columns < 1 || rows < 1 || (columns + 1L) * (rows + 1) > RigMesh2D.MaxVertices) throw new ArgumentOutOfRangeException(nameof(columns));
        var vertices = new List<Vector2>();
        var triangles = new List<int>();
        for (var row = 0; row <= rows; row++)
            for (var column = 0; column <= columns; column++) vertices.Add(new(width * column / columns, height * row / rows));
        for (var row = 0; row < rows; row++)
            for (var column = 0; column < columns; column++)
            {
                var at = row * (columns + 1) + column;
                triangles.AddRange([at, at + 1, at + columns + 2, at, at + columns + 2, at + columns + 1]);
            }
        return new() { Vertices = [.. vertices], Triangles = [.. triangles] };
    }

    /// <summary>The rig with another mesh for one sprite of a part, or without one for null. A region the part does not list yet is added to it.</summary>
    /// <param name="sprite">The sprite's name; null takes the one the part shows at rest.</param>
    /// <exception cref="ArgumentException">The rig has no such part.</exception>
    public static SpriteRigAsset WithMesh(this SpriteRigAsset rig, string part, RigMesh2D? mesh, string? sprite = null)
    {
        var (number, key) = Find(rig, part, sprite);
        var found = rig.Parts[number];
        var place = Array.FindIndex(found.Sprites, each => each.Key == key);
        RigSprite2D[] sprites = place < 0 ? [.. found.Sprites, new() { Region = key, Mesh = mesh }] : [.. found.Sprites];
        if (place >= 0) sprites[place] = sprites[place] with { Mesh = mesh };
        RigPart2D[] parts = [.. rig.Parts];
        parts[number] = found with { Sprites = sprites };
        return rig with { Parts = parts };
    }

    /// <summary>
    /// Shares the vertices of a part's mesh among bones by how near they are: a vertex follows the nearest bone alone, and
    /// between two bones the weights go over smoothly.
    /// </summary>
    /// <param name="sheet">The regions of the rig's texture, which say where the image is on its bone. Null where the parts show the whole texture.</param>
    /// <param name="textureSize">The size of the texture in pixels, for a part that shows all of it.</param>
    /// <param name="bones">The bones to choose from; empty for the part's bone and those below it, up to the bones that carry other parts.</param>
    /// <param name="falloff">How wide the change from one bone to the next is, in world units. 0 takes a third of the bones' length.</param>
    /// <exception cref="ArgumentException">The rig has no such part, bone or mesh.</exception>
    public static SpriteRigAsset AutoWeights(this SpriteRigAsset rig, string part, SpriteSheet? sheet, Vector2 textureSize = default, IReadOnlyList<string>? bones = null,
        float falloff = 0, string? sprite = null)
    {
        var (number, key) = Find(rig, part, sprite);
        var shown = rig.Parts[number].Sprites.FirstOrDefault(each => each.Key == key);
        if (shown?.Mesh is not { } mesh) throw new ArgumentException($"Sprite '{key}' of part '{part}' has no mesh.", nameof(part));
        if (!(falloff >= 0) || !float.IsFinite(falloff)) throw new ArgumentOutOfRangeException(nameof(falloff));
        int[] chosen = bones is { Count: > 0 } ? [.. bones.Select(name => Array.FindIndex(rig.Bones, bone => bone.Name == name) is >= 0 and var found ? found
            : throw new ArgumentException($"The rig has no bone '{name}'.", nameof(bones))).Distinct()] : Own(rig, rig.Parts[number].Bone);
        var rest = rig.RestPose();
        var size = sheet is null ? textureSize : new(sheet.Width, sheet.Height);
        var toRig = RigPartMesh.Create(rig, number, shown, rest, sheet, (Math.Max(1, (int)size.X), Math.Max(1, (int)size.Y)), static _ => { }).ToRig;
        var ends = Array.ConvertAll(chosen, bone => (rest[bone].Translation, Vector2.Transform(new Vector2(rig.Bones[bone].Length, 0), rest[bone])));
        if (falloff == 0)
        {
            var lengths = ends.Select(end => Vector2.Distance(end.Item1, end.Item2)).Where(length => length > 0).DefaultIfEmpty(1);
            falloff = lengths.Average() / 3;
        }
        var values = chosen.Select(_ => new float[mesh.Vertices.Length]).ToArray();
        var distances = new float[chosen.Length];
        for (var vertex = 0; vertex < mesh.Vertices.Length; vertex++)
        {
            var at = Vector2.Transform(mesh.Vertices[vertex], toRig);
            for (var bone = 0; bone < chosen.Length; bone++) distances[bone] = SpriteOutline.DistanceToSegment(at, ends[bone].Item1, ends[bone].Item2);
            var nearest = distances.Min();
            for (var bone = 0; bone < chosen.Length; bone++)
            {
                // 1 on the nearest bone and 0 for one farther by the falloff, level at both ends.
                var t = Math.Clamp(1 - (distances[bone] - nearest) / falloff, 0, 1);
                values[bone][vertex] = t * t * (3 - 2 * t);
            }
        }
        Normalize(values);
        return rig.WithMesh(part, mesh with { Weights = Weights(chosen.Select(bone => rig.Bones[bone].Name), values) }, key);
    }

    /// <summary>One dab of the weight brush, in pixels of the region.</summary>
    /// <param name="partBone">The bone of the part, which has the vertices nobody else has.</param>
    /// <param name="strength">How much of the way the vertices in the middle of the brush go, from 0 to 1.</param>
    public static RigMesh2D Paint(RigMesh2D mesh, string partBone, string bone, Vector2 center, float radius, float strength, WeightBrush2D brush = WeightBrush2D.Add)
    {
        if (!(radius > 0)) throw new ArgumentOutOfRangeException(nameof(radius));
        if (!(strength is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(strength));
        var names = mesh.Weights.Select(weights => weights.Bone).Union([partBone, bone]).ToList();
        var values = names.Select(name => mesh.Weights.FirstOrDefault(weights => weights.Bone == name)?.Values.ToArray() ?? new float[mesh.Vertices.Length]).ToArray();
        var home = values[names.IndexOf(partBone)];
        for (var vertex = 0; vertex < mesh.Vertices.Length; vertex++)
            if (values.All(each => each[vertex] <= 0)) home[vertex] = 1;
        Normalize(values);
        var before = values.Select(each => each.ToArray()).ToArray();
        var near = brush == WeightBrush2D.Smooth ? Neighbours(mesh) : [];
        var painted = names.IndexOf(bone);
        for (var vertex = 0; vertex < mesh.Vertices.Length; vertex++)
        {
            var t = 1 - Vector2.Distance(mesh.Vertices[vertex], center) / radius;
            if (t <= 0) continue;
            var amount = strength * t * t * (3 - 2 * t);
            if (brush == WeightBrush2D.Smooth)
            {
                if (near[vertex].Count > 0)
                    for (var each = 0; each < values.Length; each++)
                        values[each][vertex] = float.Lerp(before[each][vertex], near[vertex].Average(other => before[each][other]), amount);
                continue;
            }
            var now = values[painted][vertex];
            var next = float.Lerp(now, brush == WeightBrush2D.Add ? 1 : 0, amount);
            // What is taken from a bone that has the vertex alone goes to the bone of the part.
            if (now >= 1 - 1e-6f && next < now) values[painted == names.IndexOf(partBone) ? painted : names.IndexOf(partBone)][vertex] += now - next;
            else if (now < 1 - 1e-6f)
                for (var each = 0; each < values.Length; each++)
                    if (each != painted) values[each][vertex] *= (1 - next) / (1 - now);
            if (painted != names.IndexOf(partBone) || now < 1 - 1e-6f) values[painted][vertex] = next;
        }
        Normalize(values);
        return mesh with { Weights = Weights(names, values) };
    }

    /// <summary>The bone and those below it, without the bones that carry other parts and what hangs from them: a body does not follow the arms.</summary>
    private static int[] Own(SpriteRigAsset rig, string root)
    {
        var taken = rig.Parts.Select(part => part.Bone).ToHashSet(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal) { root };
        foreach (var bone in rig.BoneOrder())
            if (rig.Bones[bone].Parent is { } parent && names.Contains(parent) && !taken.Contains(rig.Bones[bone].Name)) names.Add(rig.Bones[bone].Name);
        return [.. Enumerable.Range(0, rig.Bones.Length).Where(bone => names.Contains(rig.Bones[bone].Name))];
    }

    private static (int Part, string Sprite) Find(SpriteRigAsset rig, string part, string? sprite)
    {
        ArgumentNullException.ThrowIfNull(rig);
        var number = Array.FindIndex(rig.Parts, each => each.Name == part);
        if (number < 0) throw new ArgumentException($"The rig has no part '{part}'.", nameof(part));
        return (number, sprite ?? rig.Parts[number].Sprite ?? throw new ArgumentException($"Part '{part}' shows no sprite at rest. Name one.", nameof(sprite)));
    }

    /// <summary>Keeps the four largest values of each vertex and makes them add up to 1.</summary>
    private static void Normalize(float[][] values)
    {
        if (values.Length == 0) return;
        for (var vertex = 0; vertex < values[0].Length; vertex++)
        {
            var kept = Enumerable.Range(0, values.Length).OrderByDescending(bone => values[bone][vertex]).Take(4).ToArray();
            var sum = kept.Sum(bone => values[bone][vertex]);
            for (var bone = 0; bone < values.Length; bone++)
                values[bone][vertex] = sum > 0 && kept.Contains(bone) && values[bone][vertex] / sum is >= 0.002f and var share ? share : 0;
        }
    }

    private static RigWeights2D[] Weights(IEnumerable<string> names, float[][] values) =>
        [.. names.Zip(values, (name, each) => new RigWeights2D { Bone = name, Values = Array.ConvertAll(each, value => MathF.Round(value, 4)) }).Where(weights => weights.Values.Any(value => value > 0))];

    private static List<int>[] Neighbours(RigMesh2D mesh)
    {
        var near = mesh.Vertices.Select(_ => new HashSet<int>()).ToArray();
        for (var index = 0; index < mesh.Triangles.Length; index += 3)
            for (var corner = 0; corner < 3; corner++)
            {
                var (a, b) = (mesh.Triangles[index + corner], mesh.Triangles[index + (corner + 1) % 3]);
                near[a].Add(b);
                near[b].Add(a);
            }
        return [.. near.Select(each => each.ToList())];
    }
}
