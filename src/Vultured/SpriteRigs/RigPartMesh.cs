using System.Numerics;

namespace Vultured;

/// <summary>A vertex of a part and the bones that move it, for the work on the CPU: outlines, bounds and picking.</summary>
internal readonly record struct RigVertex(Vector2 Position, SkinWeights Skin);

/// <summary>
/// One sprite of a part, ready to bend: vertices where they are in the rig at rest, their place in the texture and their four
/// bones. Made once for each sprite and shared by all frames.
/// </summary>
internal sealed class RigPartMesh
{
    public required Vector2[] Positions { get; init; }
    public required Vector2[] Uvs { get; init; }
    public required SkinWeights[] Weights { get; init; }
    public required int[] Triangles { get; init; }
    /// <summary>Smallest and largest texture coordinates the part may sample, so a filter never reaches a neighbouring region.</summary>
    public required Vector4 Clamp { get; init; }
    /// <summary>Whether the rig has a mesh for the sprite; without one it is a stiff rectangle.</summary>
    public required bool Bends { get; init; }
    public required SpriteRegion Region { get; init; }
    /// <summary>From pixels of the region to the rig at rest.</summary>
    public required Matrix3x2 ToRig { get; init; }
    public required int Bone { get; init; }
    /// <summary>For each bone that moves the part, the box of its vertices at rest.</summary>
    public required (int Bone, Vector2 Min, Vector2 Max)[] Boxes { get; init; }

    /// <summary>The closed edges around the triangles, counterclockwise. Null until <see cref="Outline"/> is first asked.</summary>
    private int[][]? _border;
    private ((float Threshold, float Tolerance) Key, RigVertex[][] Loops)? _traced;

    /// <param name="sheet">The regions of the texture, or null.</param>
    /// <param name="stored">The size of the texture as stored, which a web export may have reduced.</param>
    /// <param name="missing">Told the name of a region the texture lacks.</param>
    public static RigPartMesh Create(SpriteRigAsset rig, int part, RigSprite2D sprite, Matrix3x2[] rest, SpriteSheet? sheet, (int Width, int Height) stored, Action<string> missing)
    {
        var (width, height) = sheet is null ? stored : (sheet.Width, sheet.Height);
        var region = sprite.Region is { Length: > 0 } name ? sheet?.Find(name) : null;
        if (region is null && sprite.Region is { Length: > 0 } unknown) missing(unknown);
        region ??= new("", 0, 0, width, height);
        var bone = Array.FindIndex(rig.Bones, each => each.Name == rig.Parts[part].Bone);
        var size = new Vector2(region.Width, region.Height);
        var toRig = Matrix3x2.CreateTranslation(-region.Pivot * size) * Matrix3x2.CreateScale(1 / rig.PixelsPerUnit)
            * SpriteRigAsset.Place(sprite.Position, sprite.Rotation, sprite.Scale) * rest[bone];
        var mesh = sprite.Mesh;
        Vector2[] pixels = mesh?.Vertices ?? [Vector2.Zero, new(size.X, 0), size, new(0, size.Y)];
        var positions = Array.ConvertAll(pixels, pixel => Vector2.Transform(pixel, toRig));
        var weights = Skin(rig, mesh, pixels.Length, bone);
        var (halfX, halfY) = (0.5f / stored.Width, 0.5f / stored.Height);
        var (left, top) = ((float)region.X / width, (float)region.Y / height);
        var (right, bottom) = ((float)(region.X + region.Width) / width, (float)(region.Y + region.Height) / height);
        (halfX, halfY) = (MathF.Min(halfX, (right - left) / 2), MathF.Min(halfY, (bottom - top) / 2));

        var boxes = new Dictionary<int, (Vector2 Min, Vector2 Max)>();
        for (var vertex = 0; vertex < positions.Length; vertex++)
            for (var slot = 0; slot < 4; slot++)
                if (weights[vertex].Weights[slot] > 0)
                {
                    var joint = weights[vertex].Joint(slot);
                    var box = boxes.GetValueOrDefault(joint, (new(float.PositiveInfinity), new(float.NegativeInfinity)));
                    boxes[joint] = (Vector2.Min(box.Min, positions[vertex]), Vector2.Max(box.Max, positions[vertex]));
                }
        return new()
        {
            Positions = positions, Weights = weights, Triangles = mesh?.Triangles ?? [0, 1, 2, 0, 2, 3], Bends = mesh is not null, Region = region, ToRig = toRig, Bone = bone,
            Uvs = Array.ConvertAll(pixels, pixel => new Vector2((region.X + pixel.X) / width, (region.Y + region.Height - pixel.Y) / height)),
            Clamp = new(left + halfX, top + halfY, right - halfX, bottom - halfY),
            Boxes = [.. boxes.Select(entry => (entry.Key, entry.Value.Min, entry.Value.Max))],
        };
    }

    /// <summary>The four largest weights of each vertex, adding up to 1.</summary>
    internal static SkinWeights[] Skin(SpriteRigAsset rig, RigMesh2D? mesh, int count, int bone)
    {
        var skin = new SkinWeights[count];
        Array.Fill(skin, new SkinWeights((ushort)bone, 0, 0, 0, Vector4.UnitX));
        if (mesh is not { Weights.Length: > 0 }) return skin;
        int[] bones = [.. mesh.Weights.Select(weights => Array.FindIndex(rig.Bones, each => each.Name == weights.Bone))];
        for (var vertex = 0; vertex < count; vertex++)
        {
            Span<int> joints = [0, 0, 0, 0];
            var values = Vector4.Zero;
            for (var index = 0; index < bones.Length; index++)
            {
                var value = mesh.Weights[index].Values[vertex];
                var slot = 4;
                while (slot > 0 && value > values[slot - 1]) slot--;
                if (slot == 4) continue;
                for (var later = 3; later > slot; later--) (joints[later], values[later]) = (joints[later - 1], values[later - 1]);
                (joints[slot], values[slot]) = (bones[index], value);
            }
            var sum = values.X + values.Y + values.Z + values.W;
            if (sum > 0) skin[vertex] = new((ushort)joints[0], (ushort)joints[1], (ushort)joints[2], (ushort)joints[3], values / sum);
        }
        return skin;
    }

    /// <summary>
    /// The outline that casts a shadow, at rest and with its bones: around the mesh, or around the opaque pixels of a sprite
    /// without one.
    /// </summary>
    public RigVertex[][] Outline(Texture? texture, float threshold, float tolerance)
    {
        if (Bends)
        {
            _border ??= Border(Positions, Triangles);
            return _traced is { } known ? known.Loops : (_traced = (default, [.. _border.Select(loop => Array.ConvertAll(loop, vertex => new RigVertex(Positions[vertex], Weights[vertex])))])).Value.Loops;
        }
        if (_traced is { } traced && traced.Key == (threshold, tolerance)) return traced.Loops;
        var stiff = new SkinWeights((ushort)Bone, 0, 0, 0, Vector4.UnitX);
        RigVertex[][] loops;
        if (texture is null || SpriteOutlines.Of(texture) is not { } outlines) loops = [Array.ConvertAll(Positions, position => new RigVertex(position, stiff))];
        else
        {
            var mask = outlines.Mask;
            var scale = texture.Sprites is { } sheet ? new Vector2((float)mask.Width / sheet.Width, (float)mask.Height / sheet.Height) : Vector2.One;
            loops = [.. outlines.Trace((int)MathF.Round(Region.X * scale.X), (int)MathF.Round(Region.Y * scale.Y), Math.Max(1, (int)MathF.Round(Region.Width * scale.X)),
                    Math.Max(1, (int)MathF.Round(Region.Height * scale.Y)), threshold, tolerance)
                .Select(loop => Array.ConvertAll(loop, corner => new RigVertex(Vector2.Transform(corner / scale, ToRig), stiff)))];
        }
        // A texture that is still loading gives its pixels later.
        if (texture is not null) _traced = ((threshold, tolerance), loops);
        return loops;
    }

    /// <summary>Follows the edges that belong to a single triangle, with the triangles on their left.</summary>
    internal static int[][] Border(Vector2[] positions, int[] triangles)
    {
        var edges = new Dictionary<(int From, int To), int>();
        for (var index = 0; index < triangles.Length; index += 3)
        {
            var (a, b, c) = (triangles[index], triangles[index + 1], triangles[index + 2]);
            var turn = Cross(positions[b] - positions[a], positions[c] - positions[a]);
            if (turn == 0) continue;
            if (turn < 0) (b, c) = (c, b);
            foreach (var edge in new[] { (a, b), (b, c), (c, a) }) edges[edge] = edges.GetValueOrDefault(edge) + 1;
        }
        var leaving = new Dictionary<int, List<int>>();
        foreach (var (from, to) in edges.Keys)
            if (!edges.ContainsKey((to, from)))
            {
                if (!leaving.TryGetValue(from, out var ends)) leaving[from] = ends = [];
                ends.Add(to);
            }
        var loops = new List<int[]>();
        while (leaving.Count > 0)
        {
            var start = leaving.Keys.First();
            var loop = new List<int>();
            var at = start;
            while (leaving.TryGetValue(at, out var ends))
            {
                loop.Add(at);
                var next = ends[^1];
                ends.RemoveAt(ends.Count - 1);
                if (ends.Count == 0) leaving.Remove(at);
                at = next;
                if (at == start) break;
            }
            if (loop.Count >= 3) loops.Add([.. loop]);
        }
        return [.. loops];
    }

    internal static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
}
