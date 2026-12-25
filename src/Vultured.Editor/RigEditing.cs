using System.Numerics;

namespace Vultured.Editor;

/// <summary>What a row of the rig window's dopesheet holds.</summary>
internal enum RigTrack { Rotation, Position, Scale, Sprite, Order, Event }

/// <summary>A row of the dopesheet: a track of a bone or a part, or the events of the clip.</summary>
internal readonly record struct RigRow(RigTrack Track, string Name);

/// <summary>The bone, the part or the clip values that a key stores.</summary>
internal readonly record struct BoneValues(Vector2 Position, float Angle, Vector2 Scale);

/// <summary>
/// The operations of the rig window and of the rig tools on a <see cref="SpriteRigAsset"/>. Each returns a changed copy, so an
/// undo step is the rig before.
/// </summary>
internal static class RigEditing
{
    /// <summary>Two keys closer than this are one.</summary>
    public const float SameTime = 0.0005f;

    // ---- Component ---------------------------------------------------------------------------------------------

    public static void Check(SpriteRigSettings settings, ProjectAssets assets)
    {
        settings.Validate();
        if (settings.Rig is { Length: > 0 } rig)
        {
            if (!ProjectAssets.IsSpriteRig(rig)) throw new ArgumentException($"Choose a rig: an asset ending in {SpriteRigAsset.Extension}.");
            if (!File.Exists(assets.TextureFile(rig))) throw new FileNotFoundException($"The sprite rig '{rig}' was not found.");
        }
        if (settings.Texture is { Length: > 0 } texture)
        {
            if (!ProjectAssets.IsImage(texture)) throw new ArgumentException("Choose a PNG, JPEG, TGA, BMP or KTX2 image or an atlas in Assets.");
            if (!File.Exists(assets.TextureFile(texture))) throw new FileNotFoundException($"The image '{texture}' was not found.");
        }
    }

    /// <summary>The bones and clips an Animator on the node plays from its Sprite rig, or null when it has no rig to read.</summary>
    public static ImportedModel? ModelOf(Node node, ProjectAssets assets) =>
        node.Components?.SpriteRig?.Rig is { Length: > 0 } key && ProjectAssets.IsSpriteRig(key) && File.Exists(assets.TextureFile(key)) ? SpriteRigModel.Of(assets.ReadSpriteRig(key)) : null;

    /// <summary>A node that shows the rig, with its bones below it and an Animator on its first clip.</summary>
    public static Node Create(Scene scene, ProjectAssets assets, Node? parent, string key, Vector2 position, string? name = null)
    {
        var rig = assets.ReadSpriteRig(key);
        var resolver = scene.ResolveSpriteRig;
        try
        {
            scene.ResolveSpriteRig = _ => rig;
            var node = scene.NewSpriteRig(name ?? Path.GetFileNameWithoutExtension(key), new() { Rig = key });
            (parent ?? scene.Root).Add(node);
            node.Transform.Position = new(position, 0);
            return node;
        }
        finally { scene.ResolveSpriteRig = resolver; }
    }

    /// <summary>What will not show in the rigs of a project. A rig that cannot be read is an import problem.</summary>
    public static IEnumerable<Problem> Problems(ProjectAssets assets)
    {
        foreach (var key in assets.ListSpriteRigs())
        {
            string[] found;
            try
            {
                var rig = assets.ReadSpriteRig(key);
                if (rig.Texture is { Length: > 0 } texture && !File.Exists(assets.TextureFile(texture))) found = [$"The image '{texture}' is missing."];
                else found = [.. Problems(rig, rig.Texture is { Length: > 0 } image ? assets.ReadSprites(image) : null)];
            }
            catch (Exception error) when (error is not OutOfMemoryException) { continue; }
            foreach (var problem in found) yield return new(ProblemOrigin.Scan, ProblemSource.Assets, LogLevel.Warning, problem) { Asset = key };
        }
    }

    /// <summary>The sprites and clips that name what is not in the image.</summary>
    public static IEnumerable<string> Problems(SpriteRigAsset rig, SpriteSheet? sheet)
    {
        foreach (var part in rig.Parts)
        {
            foreach (var sprite in part.Sprites)
                if (sprite.Region is { Length: > 0 } region && sheet?.Find(region) is null) yield return $"Part '{part.Name}': the image has no region '{region}'.";
            if (part.Sprite is { Length: > 0 } shown && !Known(part, shown)) yield return $"Part '{part.Name}' shows '{shown}', which is neither one of its sprites nor a region.";
        }
        foreach (var clip in rig.Clips)
            foreach (var track in clip.Parts)
                foreach (var name in track.Sprites.Select(key => key.Sprite).Distinct())
                    if (name is { Length: > 0 } && !Known(rig.FindPart(track.Part)!, name)) yield return $"Clip '{clip.Name}' gives part '{track.Part}' the sprite '{name}', which is not there.";

        bool Known(RigPart2D part, string name) => part.Sprites.Any(sprite => sprite.Key == name) || sheet?.Find(name) is not null;
    }

    // ---- Making a rig ------------------------------------------------------------------------------------------

    /// <summary>A rig with one bone, and a part for each region of the image where the image has it.</summary>
    public static SpriteRigAsset Starter(string? texture, SpriteSheet? sheet, float pixelsPerUnit)
    {
        var root = new RigBone2D { Name = "Root", Rotation = 90, Length = 0.5f };
        if (texture is null) return new() { PixelsPerUnit = pixelsPerUnit, Bones = [root] };
        var regions = sheet?.Regions ?? [];
        var rig = new SpriteRigAsset { Texture = texture, PixelsPerUnit = pixelsPerUnit, Bones = [root] };
        if (regions.Count == 0) return AddPart(rig, "Body", "Root", null, Vector2.Zero, 0);
        foreach (var region in regions.Take(SpriteRigAsset.MaxParts))
        {
            var pivot = new Vector2(region.X + region.Pivot.X * region.Width, region.Y + (1 - region.Pivot.Y) * region.Height);
            var at = new Vector2(pivot.X - sheet!.Width / 2f, sheet.Height / 2f - pivot.Y) / pixelsPerUnit;
            rig = AddPart(rig, FreeName(region.Name.Split('/')[^1], rig.Parts.Select(part => part.Name)), "Root", region.Name, at, 0);
        }
        return rig;
    }

    public static string FreeName(string name, IEnumerable<string> taken)
    {
        var known = taken.ToHashSet(StringComparer.Ordinal);
        if (!known.Contains(name)) return name;
        var stem = name.TrimEnd("0123456789".ToCharArray());
        if (stem.Length == 0) stem = name;
        for (var number = 2; ; number++)
            if (!known.Contains(stem + number)) return stem + number;
    }

    // ---- Bones -------------------------------------------------------------------------------------------------

    public static int BoneIndex(SpriteRigAsset rig, string name) => Array.FindIndex(rig.Bones, bone => bone.Name == name) is >= 0 and var found ? found
        : throw new ArgumentException($"The rig has no bone '{name}'.");

    /// <summary>Where a bone starts and ends at rest, in the space of the rig.</summary>
    public static (Vector2 Head, Vector2 Tip) Segment(SpriteRigAsset rig, string bone)
    {
        var index = BoneIndex(rig, bone);
        var rest = rig.RestPose()[index];
        return (rest.Translation, Vector2.Transform(new Vector2(rig.Bones[index].Length, 0), rest));
    }

    /// <summary>Adds a bone from one point of the rig to another.</summary>
    public static SpriteRigAsset AddBone(SpriteRigAsset rig, string name, string? parent, Vector2 head, Vector2 tip)
    {
        var above = parent is null ? Matrix3x2.Identity : rig.RestPose()[BoneIndex(rig, parent)];
        var next = rig with { Bones = [.. rig.Bones, Between(new() { Name = name, Parent = parent }, above, head, tip)] };
        next.Validate();
        return next;
    }

    /// <summary>Puts the ends of a bone elsewhere at rest.</summary>
    /// <param name="keep">Leaves the bones below and the images on it where they are; otherwise they go with it.</param>
    public static SpriteRigAsset PlaceBone(SpriteRigAsset rig, string bone, Vector2 head, Vector2 tip, bool keep)
    {
        var index = BoneIndex(rig, bone);
        var above = rig.Bones[index].Parent is { } parent ? rig.RestPose()[BoneIndex(rig, parent)] : Matrix3x2.Identity;
        return SetBone(rig, bone, Between(rig.Bones[index], above, head, tip), keep);
    }

    private static RigBone2D Between(RigBone2D bone, Matrix3x2 above, Vector2 head, Vector2 tip)
    {
        if (!Matrix3x2.Invert(above, out var inverse)) throw new ArgumentException("The bone above has no size.");
        var (from, to) = (Vector2.Transform(head, inverse), Vector2.Transform(tip, inverse));
        var along = to - from;
        return bone with
        {
            Position = Round(from), Length = MathF.Round(along.Length() / MathF.Abs(bone.Scale.X), 4),
            Rotation = along.Length() > 1e-5f ? MathF.Round(MathF.Atan2(along.Y, along.X) * (180 / MathF.PI), 2) : bone.Rotation,
        };
    }

    /// <summary>Gives a bone other values at rest, or another bone to hang from.</summary>
    /// <param name="keep">As in <see cref="PlaceBone"/>.</param>
    public static SpriteRigAsset SetBone(SpriteRigAsset rig, string name, RigBone2D bone, bool keep)
    {
        var index = BoneIndex(rig, name);
        if (bone.Name != name) throw new ArgumentException("Rename a bone with RenameBone.");
        for (var above = bone.Parent; above is not null; above = rig.Bones[BoneIndex(rig, above)].Parent)
            if (above == name) throw new ArgumentException($"Bone '{name}' cannot hang from itself or a bone below it.");
        var next = rig with { Bones = [.. rig.Bones.Select((each, at) => at == index ? bone : each)] };
        next.Validate();
        return keep ? Hold(rig, next, name) : next;
    }

    /// <summary>Hangs a bone from another, or from the rig for null, and leaves everything where it is.</summary>
    public static SpriteRigAsset Reparent(SpriteRigAsset rig, string name, string? parent)
    {
        var index = BoneIndex(rig, name);
        var rest = rig.RestPose();
        var above = parent is null ? Matrix3x2.Identity : rest[BoneIndex(rig, parent)];
        return SetBone(rig, name, Within(rig.Bones[index] with { Parent = parent }, rest[index], above), keep: false);
    }

    /// <summary>Moves what hangs from a changed bone back to where it was.</summary>
    private static SpriteRigAsset Hold(SpriteRigAsset before, SpriteRigAsset after, string name)
    {
        var (old, rest) = (before.RestPose(), after.RestPose());
        var index = BoneIndex(after, name);
        if (!Matrix3x2.Invert(rest[index], out var inverse)) return after;
        return after with
        {
            Bones = [.. after.Bones.Select((bone, at) => bone.Parent == name ? Within(bone, old[at], rest[index]) : bone)],
            Parts = [.. after.Parts.Select(part => part.Bone == name ? part with { Sprites = [.. part.Sprites.Select(sprite => Within(sprite, old[index] * inverse))] } : part)],
        };
    }

    private static RigBone2D Within(RigBone2D bone, Matrix3x2 world, Matrix3x2 above)
    {
        if (!Matrix3x2.Invert(above, out var inverse)) return bone;
        var (position, rotation, scale) = Split(world * inverse);
        return bone with { Position = position, Rotation = rotation, Scale = scale };
    }

    private static RigSprite2D Within(RigSprite2D sprite, Matrix3x2 move)
    {
        var (position, rotation, scale) = Split(SpriteRigAsset.Place(sprite.Position, sprite.Rotation, sprite.Scale) * move);
        return sprite with { Position = position, Rotation = rotation, Scale = scale };
    }

    /// <summary>The position, angle and scale of a matrix. A skew is lost.</summary>
    internal static (Vector2 Position, float Rotation, Vector2 Scale) Split(Matrix3x2 matrix)
    {
        var width = new Vector2(matrix.M11, matrix.M12).Length();
        return (Round(matrix.Translation), MathF.Round(MathF.Atan2(matrix.M12, matrix.M11) * (180 / MathF.PI), 3), Round(new(width, width > 0 ? matrix.GetDeterminant() / width : 1)));
    }

    private static Vector2 Round(Vector2 value) => new(MathF.Round(value.X, 5), MathF.Round(value.Y, 5));

    /// <summary>Removes a bone. What hangs from it goes to the bone above it and stays where it is.</summary>
    public static SpriteRigAsset RemoveBone(SpriteRigAsset rig, string name)
    {
        var bone = rig.Bones[BoneIndex(rig, name)];
        if (rig.Bones.Length == 1) throw new ArgumentException("A rig needs a bone.");
        var parts = rig.Parts.Where(part => part.Bone == name).Select(part => part.Name).ToHashSet();
        var heir = bone.Parent ?? rig.Bones.FirstOrDefault(each => each.Parent == name)?.Name ?? rig.Bones.First(each => each.Name != name).Name;
        foreach (var child in rig.Bones.Where(each => each.Parent == name).ToArray()) rig = Reparent(rig, child.Name, bone.Parent);
        foreach (var part in parts) rig = AttachPart(rig, part, heir);
        var next = rig with
        {
            Bones = [.. rig.Bones.Where(each => each.Name != name)],
            Parts = [.. rig.Parts.Select(part => part with { Sprites = [.. part.Sprites.Select(sprite => sprite.Mesh is { } mesh ? sprite with { Mesh = GiveWeights(mesh, name, heir) } : sprite)] })],
            Clips = [.. rig.Clips.Select(clip => clip with { Bones = [.. clip.Bones.Where(track => track.Bone != name)] })],
        };
        next.Validate();
        return next;
    }

    private static RigMesh2D GiveWeights(RigMesh2D mesh, string from, string to)
    {
        if (mesh.Weights.FirstOrDefault(weights => weights.Bone == from) is not { } given) return mesh;
        var heir = mesh.Weights.FirstOrDefault(weights => weights.Bone == to)?.Values ?? new float[mesh.Vertices.Length];
        return mesh with { Weights = [.. mesh.Weights.Where(weights => weights.Bone != from && weights.Bone != to), new() { Bone = to, Values = [.. heir.Zip(given.Values, (a, b) => a + b)] }] };
    }

    public static SpriteRigAsset RenameBone(SpriteRigAsset rig, string name, string to)
    {
        _ = BoneIndex(rig, name);
        string New(string each) => each == name ? to : each;
        var next = rig with
        {
            Bones = [.. rig.Bones.Select(bone => bone with { Name = New(bone.Name), Parent = bone.Parent is { } parent ? New(parent) : null })],
            Parts = [.. rig.Parts.Select(part => part with
            {
                Bone = New(part.Bone),
                Sprites = [.. part.Sprites.Select(sprite => sprite.Mesh is { } mesh ? sprite with { Mesh = mesh with { Weights = [.. mesh.Weights.Select(weights => weights with { Bone = New(weights.Bone) })] } } : sprite)],
            })],
            Clips = [.. rig.Clips.Select(clip => clip with { Bones = [.. clip.Bones.Select(track => track with { Bone = New(track.Bone) })] })],
        };
        next.Validate();
        return next;
    }

    // ---- Parts -------------------------------------------------------------------------------------------------

    public static int PartIndex(SpriteRigAsset rig, string name) => Array.FindIndex(rig.Parts, part => part.Name == name) is >= 0 and var found ? found
        : throw new ArgumentException($"The rig has no part '{name}'.");

    /// <summary>Adds a part in front of the others that shows a region, with its pivot at a point of the rig.</summary>
    public static SpriteRigAsset AddPart(SpriteRigAsset rig, string name, string bone, string? region, Vector2 position, float rotation)
    {
        var rest = rig.RestPose()[BoneIndex(rig, bone)];
        if (!Matrix3x2.Invert(rest, out var inverse)) throw new ArgumentException($"Bone '{bone}' has no size.");
        var sprite = Within(new RigSprite2D { Name = region is null ? "image" : null, Region = region, Position = position, Rotation = rotation }, inverse);
        var next = rig with { Parts = [.. rig.Parts, new() { Name = name, Bone = bone, Sprite = sprite.Key, Sprites = [sprite] }] };
        next.Validate();
        return next;
    }

    public static SpriteRigAsset SetPart(SpriteRigAsset rig, string name, Func<RigPart2D, RigPart2D> change)
    {
        var index = PartIndex(rig, name);
        var next = rig with { Parts = [.. rig.Parts.Select((part, at) => at == index ? change(part) : part)] };
        if (next.Parts[index].Name is var to && to != name)
            next = next with { Clips = [.. next.Clips.Select(clip => clip with { Parts = [.. clip.Parts.Select(track => track.Part == name ? track with { Part = to } : track)] })] };
        next.Validate();
        return next;
    }

    /// <summary>Changes one sprite of a part, by its name. A region that the part does not list yet is added.</summary>
    public static SpriteRigAsset SetSprite(SpriteRigAsset rig, string part, string sprite, Func<RigSprite2D, RigSprite2D> change) => SetPart(rig, part, found =>
    {
        var at = Array.FindIndex(found.Sprites, each => each.Key == sprite);
        if (at < 0) return found with { Sprites = [.. found.Sprites, change(new() { Region = sprite })] };
        var next = change(found.Sprites[at]);
        return found with { Sprite = found.Sprite == sprite ? next.Key : found.Sprite, Sprites = [.. found.Sprites.Select((each, index) => index == at ? next : each)] };
    });

    /// <summary>Puts a part on another bone and leaves its images where they are.</summary>
    public static SpriteRigAsset AttachPart(SpriteRigAsset rig, string name, string bone)
    {
        var rest = rig.RestPose();
        var move = rest[BoneIndex(rig, rig.Parts[PartIndex(rig, name)].Bone)] * (Matrix3x2.Invert(rest[BoneIndex(rig, bone)], out var inverse) ? inverse : Matrix3x2.Identity);
        return SetPart(rig, name, part => part with { Bone = bone, Sprites = [.. part.Sprites.Select(sprite => Within(sprite, move))] });
    }

    public static SpriteRigAsset RemovePart(SpriteRigAsset rig, string name)
    {
        _ = PartIndex(rig, name);
        return rig with
        {
            Parts = [.. rig.Parts.Where(part => part.Name != name)],
            Clips = [.. rig.Clips.Select(clip => clip with { Parts = [.. clip.Parts.Where(track => track.Part != name)] })],
        };
    }

    /// <summary>Moves a part by places in the list, which is the drawing order from back to front. Returns the same rig at the end of the list.</summary>
    public static SpriteRigAsset MovePart(SpriteRigAsset rig, string name, int places)
    {
        var from = PartIndex(rig, name);
        var to = Math.Clamp(from + places, 0, rig.Parts.Length - 1);
        if (to == from) return rig;
        var parts = rig.Parts.ToList();
        var part = parts[from];
        parts.RemoveAt(from);
        parts.Insert(to, part);
        return rig with { Parts = [.. parts] };
    }

    /// <summary>Makes the picture show the sprite of the selected part that the tools change, whatever the clip shows there.</summary>
    /// <param name="sprite">Null for the one the part shows at rest.</param>
    public static SpriteRigPartSettings[] ShownParts(SpriteRigAsset rig, string? part, string? sprite) =>
        part is not null && rig.FindPart(part) is { } found ? [new() { Part = part, Sprite = sprite ?? found.Sprite ?? "" }] : [];

    /// <summary>The sprite whose mesh and place the tools change: the named one, or what the part shows at rest.</summary>
    public static RigSprite2D SpriteOf(SpriteRigAsset rig, string part, string? sprite = null)
    {
        var found = rig.Parts[PartIndex(rig, part)];
        var key = sprite is { Length: > 0 } ? sprite : found.Sprite ?? throw new ArgumentException($"Part '{part}' shows no sprite at rest. Name one.");
        return found.Sprites.FirstOrDefault(each => each.Key == key) ?? new RigSprite2D { Region = key };
    }

    // ---- Mesh --------------------------------------------------------------------------------------------------

    /// <summary>The pixels and regions of an image as the game gets it.</summary>
    public static (AlphaMask Mask, SpriteSheet? Sheet) Image(ProjectAssets assets, string key)
    {
        using var stream = ((TextureAsset)assets.LoadImported(key)).Open();
        var data = CookedTexture.ReadData(stream);
        return (AlphaMask.FromRgba(data.Width, data.Height, data.DecodeLevel(0)), data.Sprites);
    }

    /// <summary>Gives a sprite of a part a mesh around its visible pixels, and its weights when the part has bones to share.</summary>
    /// <param name="bones">The bones that bend it. Empty takes the part's bone and those below it.</param>
    public static SpriteRigAsset GenerateMesh(SpriteRigAsset rig, string part, string? sprite, AlphaMask mask, SpriteSheet? sheet, float spacing, int padding, string[] bones, float falloff)
    {
        var shown = SpriteOf(rig, part, sprite);
        var region = shown.Region is { Length: > 0 } name ? sheet?.Find(name) ?? throw new ArgumentException($"The image has no region '{name}'.") : null;
        var mesh = region is null ? RigMeshes.FromMask(mask, 0, 0, mask.Width, mask.Height, spacing, padding)
            : RigMeshes.FromMask(mask, region.X, region.Y, region.Width, region.Height, spacing, padding);
        return rig.WithMesh(part, mesh, shown.Key).AutoWeights(part, sheet, new(mask.Width, mask.Height), bones, falloff, shown.Key);
    }

    /// <summary>Moves a vertex, unless a triangle would turn over. Returns the same mesh when it would.</summary>
    public static RigMesh2D MoveVertex(RigMesh2D mesh, int vertex, Vector2 to)
    {
        if ((uint)vertex >= (uint)mesh.Vertices.Length) throw new ArgumentException($"The mesh has no vertex {vertex}.");
        Vector2[] vertices = [.. mesh.Vertices];
        vertices[vertex] = to;
        for (var index = 0; index < mesh.Triangles.Length; index += 3)
        {
            var corners = mesh.Triangles.AsSpan(index, 3);
            if (corners.Contains(vertex) && Area(vertices, corners[0], corners[1], corners[2]) * Area(mesh.Vertices, corners[0], corners[1], corners[2]) <= 0) return mesh;
        }
        return mesh with { Vertices = vertices };
    }

    /// <summary>Adds a vertex: inside a triangle or on an edge it splits it, outside it makes a triangle with the nearest edge of the outline.</summary>
    public static RigMesh2D AddVertex(RigMesh2D mesh, Vector2 at)
    {
        var added = mesh.Vertices.Length;
        if (added >= RigMesh2D.MaxVertices) throw new ArgumentException($"A mesh has at most {RigMesh2D.MaxVertices} vertices.");
        var triangles = mesh.Triangles.ToList();
        Vector2[] vertices = [.. mesh.Vertices, at];
        for (var index = 0; index < mesh.Triangles.Length; index += 3)
        {
            var (a, b, c) = (mesh.Triangles[index], mesh.Triangles[index + 1], mesh.Triangles[index + 2]);
            var whole = Area(vertices, a, b, c);
            if (whole == 0) continue;
            var share = new Vector3(Area(vertices, added, b, c), Area(vertices, a, added, c), Area(vertices, a, b, added)) / whole;
            if (share.X < 0 || share.Y < 0 || share.Z < 0) continue;
            if (Math.Max(share.X, Math.Max(share.Y, share.Z)) > 0.999f) return mesh;
            // Next to an edge the triangle on its other side is split too, or a sliver would open there.
            if (share.X < 0.02f) return Split(b, c, share);
            if (share.Y < 0.02f) return Split(c, a, share);
            if (share.Z < 0.02f) return Split(a, b, share);
            triangles.RemoveRange(index, 3);
            triangles.AddRange([a, b, added, b, c, added, c, a, added]);
            return Done(share);

            RigMesh2D Split(int from, int to, Vector3 weights)
            {
                triangles.Clear();
                for (var each = 0; each < mesh.Triangles.Length; each += 3)
                {
                    int[] corners = [mesh.Triangles[each], mesh.Triangles[each + 1], mesh.Triangles[each + 2]];
                    var side = Array.FindIndex(corners, corner => corner != from && corner != to);
                    if (!corners.Contains(from) || !corners.Contains(to)) triangles.AddRange(corners);
                    else triangles.AddRange([corners[side], corners[(side + 1) % 3], added, corners[side], added, corners[(side + 2) % 3]]);
                }
                return Done(weights);
            }

            RigMesh2D Done(Vector3 weights) => new()
            {
                Vertices = vertices, Triangles = [.. triangles],
                Weights = [.. mesh.Weights.Select(own => own with { Values = [.. own.Values, own.Values[a] * weights.X + own.Values[b] * weights.Y + own.Values[c] * weights.Z] })],
            };
        }

        var border = RigPartMesh.Border(mesh.Vertices, mesh.Triangles).SelectMany(loop => loop.Select((from, index) => (From: from, To: loop[(index + 1) % loop.Length]))).ToArray();
        var nearest = border.Where(edge => Area(vertices, edge.To, edge.From, added) != 0)
            .OrderBy(edge => SpriteOutline.DistanceToSegment(at, vertices[edge.From], vertices[edge.To])).FirstOrDefault((From: -1, To: -1));
        if (nearest.From < 0) return mesh;
        var turned = Area(vertices, nearest.From, nearest.To, added) * Area(mesh.Vertices, mesh.Triangles[0], mesh.Triangles[1], mesh.Triangles[2]) < 0;
        triangles.AddRange(turned ? [nearest.To, nearest.From, added] : [nearest.From, nearest.To, added]);
        return new()
        {
            Vertices = vertices, Triangles = [.. triangles],
            Weights = [.. mesh.Weights.Select(own => own with { Values = [.. own.Values, (own.Values[nearest.From] + own.Values[nearest.To]) / 2] })],
        };
    }

    /// <summary>Removes a vertex by drawing it into a neighbour, the nearest one for which no triangle turns over. Returns the same mesh when there is none.</summary>
    public static RigMesh2D RemoveVertex(RigMesh2D mesh, int vertex)
    {
        if ((uint)vertex >= (uint)mesh.Vertices.Length) throw new ArgumentException($"The mesh has no vertex {vertex}.");
        if (mesh.Triangles.Length <= 3) return mesh;
        var around = Enumerable.Range(0, mesh.Triangles.Length / 3).Select(index => mesh.Triangles[(index * 3)..(index * 3 + 3)]).ToArray();
        var touching = around.Where(corners => corners.Contains(vertex)).ToArray();
        // A corner of the outline goes along the outline, so that the hole beside it stays shut.
        var border = RigPartMesh.Border(mesh.Vertices, mesh.Triangles).FirstOrDefault(loop => loop.Contains(vertex));
        var place = border is null ? -1 : Array.IndexOf(border, vertex);
        var candidates = border is null ? touching.SelectMany(corners => corners).Where(corner => corner != vertex).Distinct()
            : [border[(place + 1) % border.Length], border[(place + border.Length - 1) % border.Length]];
        foreach (var heir in candidates.OrderBy(corner => Vector2.DistanceSquared(mesh.Vertices[corner], mesh.Vertices[vertex])))
        {
            var kept = around.Where(corners => !(corners.Contains(vertex) && corners.Contains(heir))).ToArray();
            if (kept.Length == 0 || kept.Where(corners => corners.Contains(vertex)).Any(corners =>
                    Area(mesh.Vertices, corners[0], corners[1], corners[2]) * Area(mesh.Vertices, Moved(corners[0]), Moved(corners[1]), Moved(corners[2])) <= 0)) continue;
            var used = kept.SelectMany(corners => corners.Select(Moved)).Distinct().Order().ToArray();
            var numbers = used.Select((old, index) => (old, index)).ToDictionary(entry => entry.old, entry => entry.index);
            return new()
            {
                Vertices = [.. used.Select(old => mesh.Vertices[old])], Triangles = [.. kept.SelectMany(corners => corners.Select(corner => numbers[Moved(corner)]))],
                Weights = [.. mesh.Weights.Select(own => own with { Values = [.. used.Select(old => own.Values[old])] })],
            };

            int Moved(int corner) => corner == vertex ? heir : corner;
        }
        return mesh;
    }

    private static float Area(Vector2[] vertices, int a, int b, int c) => RigPartMesh.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);

    // ---- Clips -------------------------------------------------------------------------------------------------

    public static int ClipIndex(SpriteRigAsset rig, string name) => Array.FindIndex(rig.Clips, clip => clip.Name == name) is >= 0 and var found ? found
        : throw new ArgumentException($"The rig has no clip '{name}'.");

    public static SpriteRigAsset SetClip(SpriteRigAsset rig, string name, Func<RigClip2D, RigClip2D> change)
    {
        var index = ClipIndex(rig, name);
        var next = rig with { Clips = [.. rig.Clips.Select((clip, at) => at == index ? change(clip) : clip)] };
        next.Validate();
        return next;
    }

    public static SpriteRigAsset AddClip(SpriteRigAsset rig, string name, RigClip2D? copy = null)
    {
        var next = rig with { Clips = [.. rig.Clips, (copy ?? new() { Name = name, Duration = 1 }) with { Name = name }] };
        next.Validate();
        return next;
    }

    /// <summary>The bones and parts of a rig as a clip shows them at a time. Null shows the rest pose.</summary>
    public static AnimationPose Pose(SpriteRigAsset rig, string? clip, float time, IReadOnlyDictionary<string, BoneValues>? moved = null)
    {
        var model = SpriteRigModel.Of(rig);
        var pose = new AnimationPose(new AnimationRig(model));
        if (clip is not null && model.Animations.FirstOrDefault(each => each.Name == clip) is { } animation) pose.Sample(animation, animation.Wrap(time, loop: false));
        foreach (var (name, values) in moved ?? new Dictionary<string, BoneValues>())
        {
            var bone = Array.FindIndex(rig.Bones, each => each.Name == name);
            if (bone < 0) continue;
            (pose.Translation[bone], pose.Rotation[bone], pose.Scale[bone]) = (new(values.Position, 0), SpriteRigModel.Turn(values.Angle), new(values.Scale, 1));
            pose.Animated[bone] = PoseParts.Translation | PoseParts.Rotation | PoseParts.Scale;
        }
        return pose;
    }

    public static BoneValues Values(AnimationPose pose, int bone) =>
        new(new(pose.Translation[bone].X, pose.Translation[bone].Y), SpriteRigModel.Angle(pose.Rotation[bone]), new(pose.Scale[bone].X, pose.Scale[bone].Y));

    /// <summary>Where a bone of a pose is, in the space of the rig.</summary>
    public static Matrix3x2 Place(SpriteRigAsset rig, AnimationPose pose, int bone)
    {
        var values = Values(pose, bone);
        var local = SpriteRigAsset.Place(values.Position, values.Angle, values.Scale);
        return rig.Bones[bone].Parent is { } parent ? local * Place(rig, pose, BoneIndex(rig, parent)) : local;
    }

    /// <summary>The local values of a posed bone whose tip, or whose start for <paramref name="head"/>, goes to a point of the rig.</summary>
    public static BoneValues Aim(SpriteRigAsset rig, AnimationPose pose, string name, Vector2 to, bool head)
    {
        var bone = BoneIndex(rig, name);
        var values = Values(pose, bone);
        var above = rig.Bones[bone].Parent is { } parent ? Place(rig, pose, BoneIndex(rig, parent)) : Matrix3x2.Identity;
        if (!Matrix3x2.Invert(above, out var inverse)) return values;
        var at = Vector2.Transform(to, inverse);
        if (head) return values with { Position = Round(at) };
        var along = at - values.Position;
        return along.Length() < 1e-5f ? values : values with { Angle = MathF.Round(MathF.Atan2(along.Y, along.X) * (180 / MathF.PI), 2) };
    }

    /// <summary>Stores values of a bone at a time of a clip, in the tracks given. A key at that time is replaced.</summary>
    public static SpriteRigAsset KeyBone(SpriteRigAsset rig, string clip, float time, string bone, BoneValues values, params ReadOnlySpan<RigTrack> tracks)
    {
        _ = BoneIndex(rig, bone);
        var chosen = tracks.ToArray();
        return SetClip(rig, clip, found =>
        {
            var at = Array.FindIndex(found.Bones, each => each.Bone == bone);
            var track = at < 0 ? new() { Bone = bone, Ease = RigEase2D.Smooth } : found.Bones[at];
            foreach (var kind in chosen)
                track = kind switch
                {
                    RigTrack.Rotation => track with { Rotation = Put(track.Rotation, new(time, Near(track.Rotation, time, values.Angle)), Time) },
                    RigTrack.Position => track with { Position = Put(track.Position, new(time, values.Position.X, values.Position.Y), Time) },
                    RigTrack.Scale => track with { Scale = Put(track.Scale, new(time, values.Scale.X, values.Scale.Y), Time) },
                    _ => throw new ArgumentException($"A bone has no {kind} track."),
                };
            return found with { Bones = at < 0 ? [.. found.Bones, track] : [.. found.Bones.Select((each, index) => index == at ? track : each)] };
        });
    }

    /// <summary>
    /// Stores posed bones at a time of a clip, as one change: the tracks given, or for none the whole pose of each bone, with its
    /// scale only where the pose changes it.
    /// </summary>
    /// <param name="moved">The loose values of bones, over what the clip shows.</param>
    public static SpriteRigAsset KeyPose(SpriteRigAsset rig, string clip, float time, IReadOnlyDictionary<string, BoneValues> moved, IEnumerable<string> bones, params ReadOnlySpan<RigTrack> tracks)
    {
        var (pose, before) = (Pose(rig, clip, time, moved), Pose(rig, clip, time));
        foreach (var bone in bones)
        {
            var index = BoneIndex(rig, bone);
            var values = Values(pose, index);
            RigTrack[] whole = Same(values.Scale, Values(before, index).Scale) ? [RigTrack.Rotation, RigTrack.Position] : [RigTrack.Rotation, RigTrack.Position, RigTrack.Scale];
            rig = KeyBone(rig, clip, time, bone, values, tracks.Length == 0 ? whole : tracks);
        }
        return rig;
    }

    /// <summary>Whether a clip shows a bone with these values at a time, so that they need no key.</summary>
    public static bool Shows(SpriteRigAsset rig, string clip, float time, string bone, BoneValues values)
    {
        var shown = Values(Pose(rig, clip, time), BoneIndex(rig, bone));
        return Same(shown.Position, values.Position) && Same(shown.Scale, values.Scale) && MathF.Abs(MathF.IEEERemainder(shown.Angle - values.Angle, 360)) < 0.01f;
    }

    private static bool Same(Vector2 a, Vector2 b) => Vector2.Distance(a, b) < 1e-4f;

    /// <summary>Stores the sprite or the order of a part from a time of a clip on.</summary>
    public static SpriteRigAsset KeyPart(SpriteRigAsset rig, string clip, float time, string part, Func<RigPartTrack2D, RigPartTrack2D> put)
    {
        _ = PartIndex(rig, part);
        return SetClip(rig, clip, found =>
        {
            var at = Array.FindIndex(found.Parts, each => each.Part == part);
            var track = put(at < 0 ? new() { Part = part } : found.Parts[at]);
            return found with { Parts = at < 0 ? [.. found.Parts, track] : [.. found.Parts.Select((each, index) => index == at ? track : each)] };
        });
    }

    public static SpriteRigAsset KeySprite(SpriteRigAsset rig, string clip, float time, string part, string? sprite) =>
        KeyPart(rig, clip, time, part, track => track with { Sprites = Put(track.Sprites, new(time, sprite), Time) });

    public static SpriteRigAsset KeyOrder(SpriteRigAsset rig, string clip, float time, string part, int order) =>
        KeyPart(rig, clip, time, part, track => track with { Order = Put(track.Order, new(time, order), Time) });

    public static SpriteRigAsset AddEvent(SpriteRigAsset rig, string clip, float time, string name) =>
        SetClip(rig, clip, found => found with { Events = [.. found.Events.Append(new(name, time)).OrderBy(marker => marker.Time)] });

    /// <summary>The angle that is a whole number of turns from <paramref name="angle"/> and nearest to the key before, so that a clip never turns the long way.</summary>
    private static float Near(RigAngleKey2D[] keys, float time, float angle)
    {
        var before = keys.LastOrDefault(key => key.Time < time - SameTime, keys.FirstOrDefault(new RigAngleKey2D(0, angle)));
        return MathF.Round(before.Angle + MathF.IEEERemainder(angle - before.Angle, 360), 3);
    }

    private static float Time(RigAngleKey2D key) => key.Time;
    private static float Time(RigVectorKey2D key) => key.Time;
    private static float Time(RigSpriteKey2D key) => key.Time;
    private static float Time(RigOrderKey2D key) => key.Time;

    private static T[] Put<T>(T[] keys, T key, Func<T, float> time) => time(key) >= 0
        ? [.. keys.Where(each => MathF.Abs(time(each) - time(key)) > SameTime).Append(key).OrderBy(time)]
        : throw new ArgumentException("A key needs a time from 0.");

    /// <summary>The rows of a clip's dopesheet with the times of their keys, the bones in the order of the rig.</summary>
    public static IEnumerable<(RigRow Row, float[] Times)> Rows(SpriteRigAsset rig, RigClip2D clip)
    {
        foreach (var bone in rig.Bones)
        {
            if (clip.Bones.FirstOrDefault(track => track.Bone == bone.Name) is not { } track) continue;
            if (track.Rotation.Length > 0) yield return (new(RigTrack.Rotation, bone.Name), [.. track.Rotation.Select(Time)]);
            if (track.Position.Length > 0) yield return (new(RigTrack.Position, bone.Name), [.. track.Position.Select(Time)]);
            if (track.Scale.Length > 0) yield return (new(RigTrack.Scale, bone.Name), [.. track.Scale.Select(Time)]);
        }
        foreach (var part in rig.Parts)
        {
            if (clip.Parts.FirstOrDefault(track => track.Part == part.Name) is not { } track) continue;
            if (track.Sprites.Length > 0) yield return (new(RigTrack.Sprite, part.Name), [.. track.Sprites.Select(Time)]);
            if (track.Order.Length > 0) yield return (new(RigTrack.Order, part.Name), [.. track.Order.Select(Time)]);
        }
        if (clip.Events.Length > 0) yield return (new(RigTrack.Event, ""), [.. clip.Events.Select(marker => marker.Time)]);
    }

    /// <summary>Moves keys by <paramref name="shift"/> seconds, or removes them for null. They replace the keys they land on, and stop at 0 together. Returns the same rig when nothing changes.</summary>
    public static SpriteRigAsset EditKeys(SpriteRigAsset rig, string clip, IReadOnlyCollection<(RigRow Row, float Time)> keys, float? shift)
    {
        if (keys.Count == 0) return rig;
        if (shift is { } wanted) shift = MathF.Max(wanted, -keys.Min(key => key.Time));
        if (shift == 0 || !Rows(rig, rig.Clips[ClipIndex(rig, clip)]).Any(row => row.Times.Any(time => Chosen(row.Row, time)))) return rig;
        return SetClip(rig, clip, found => found with
        {
            Bones = [.. found.Bones.Select(track => track with
            {
                Rotation = Edit(new(RigTrack.Rotation, track.Bone), track.Rotation, Time, (key, time) => key with { Time = time }),
                Position = Edit(new(RigTrack.Position, track.Bone), track.Position, Time, (key, time) => key with { Time = time }),
                Scale = Edit(new(RigTrack.Scale, track.Bone), track.Scale, Time, (key, time) => key with { Time = time }),
            }).Where(track => track.Rotation.Length + track.Position.Length + track.Scale.Length > 0)],
            Parts = [.. found.Parts.Select(track => track with
            {
                Sprites = Edit(new(RigTrack.Sprite, track.Part), track.Sprites, Time, (key, time) => key with { Time = time }),
                Order = Edit(new(RigTrack.Order, track.Part), track.Order, Time, (key, time) => key with { Time = time }),
            }).Where(track => track.Sprites.Length + track.Order.Length > 0)],
            // Two events may share a moment.
            Events = [.. found.Events.Where(marker => shift is not null || !Chosen(new(RigTrack.Event, ""), marker.Time))
                .Select(marker => Chosen(new(RigTrack.Event, ""), marker.Time) ? marker with { Time = At(marker.Time) } : marker).OrderBy(marker => marker.Time)],
        });

        T[] Edit<T>(RigRow row, T[] all, Func<T, float> time, Func<T, float, T> with)
        {
            if (!all.Any(key => Chosen(row, time(key)))) return all;
            var kept = all.Where(key => !Chosen(row, time(key))).ToArray();
            if (shift is null) return kept;
            foreach (var key in all.Where(key => Chosen(row, time(key)))) kept = Put(kept, with(key, At(time(key))), time);
            return kept;
        }

        float At(float time) => MathF.Max(0, MathF.Round(time + shift!.Value, 4));
        bool Chosen(RigRow row, float time) => keys.Any(key => key.Row == row && MathF.Abs(key.Time - time) <= SameTime);
    }
}
