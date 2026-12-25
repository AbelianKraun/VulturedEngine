using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>The operations of the Rig editor window, for scripts and agents.</summary>
internal sealed partial class EditorTools
{
    private enum RigBoneAction { Add, Set, Remove, Rename }
    private enum RigMeshAction { Generate, Rectangle, Remove, MoveVertex, AddVertex, RemoveVertex, AutoWeights, Paint }
    private enum RigKeyAction { Set, Remove, Move }

    private Operation[] RigTools() =>
    [
        Sync("sprite_rig_read", "Read a .rig2d file: the bones, parts, meshes and clips of a character made of sprites.", true, a => RigInfo(a.Text("asset"), Assets.ReadSpriteRig(a.Text("asset")), whole: true), [AssetPath()]),
        Sync("sprite_rig_set", "Create or change a .rig2d file. A list in settings replaces the whole one the rig had. docs/SPRITE_RIGS.md describes the format.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var exists = File.Exists(Assets.TextureFile(key));
            JsonObject rig;
            if (exists) rig = JsonNode.Parse(Assets.ReadSpriteRig(key).ToJson())!.AsObject();
            else
            {
                // A new rig starts with a part for each region of the image.
                var texture = a.TryGetProperty("settings", out var given) && given.TryGetProperty("texture", out var image) && image.ValueKind == JsonValueKind.String ? image.GetString() : null;
                rig = JsonNode.Parse(RigEditing.Starter(texture, texture is null ? null : Assets.ReadSprites(texture), a.Number("pixelsPerUnit") ?? SpriteSettings.DefaultPixelsPerUnit).ToJson())!.AsObject();
            }
            if (a.TryGetProperty("settings", out var settings))
                foreach (var field in settings.EnumerateObject()) rig[field.Name] = JsonNode.Parse(field.Value.GetRawText());
            return SaveRig(key, SpriteRigAsset.Parse(rig.ToJsonString()), overwrite: exists);
        }, [Value("asset", $"Path relative to Assets, ending in {SpriteRigAsset.Extension}."),
            new Parameter("settings", "object", "texture, normalMap, emissionMap, pixelsPerUnit; bones [{name, parent, position [x, y], rotation in degrees, scale [x, y], length}]; "
                + "parts [{name, bone, sprite, order, sprites [{name, region, position, rotation, scale, mesh {vertices [[x, y]], triangles [], weights [{bone, values []}]}}]}]; "
                + "clips [{name, loop, duration, bones [{bone, ease (Linear, Step, Smooth), rotation [{time, angle}], position [{time, x, y}], scale [{time, x, y}]}], parts [{part, sprites [{time, sprite}], order [{time, order}]}], events [{name, time}]}].", false),
            new Parameter("pixelsPerUnit", "number", "For a new rig. Default 100.", false)]),
        Sync("sprite_rig_bone", "Add, set, remove or rename a bone of a .rig2d file. Points are in the space of the rig, in world units.", false, a => EditRigAsset(a, rig =>
        {
            var name = a.Text("bone");
            var keep = a.Flag("keepInPlace") ?? true;
            switch (Choice(a, "action", RigBoneAction.Set))
            {
                case RigBoneAction.Add:
                    return RigEditing.AddBone(rig, name, a.TextOrNull("parent"), RigPoint(a, "head") ?? throw new ArgumentException("Add needs head."), RigPoint(a, "tip") ?? throw new ArgumentException("Add needs tip."));
                case RigBoneAction.Remove: return RigEditing.RemoveBone(rig, name);
                case RigBoneAction.Rename: return RigEditing.RenameBone(rig, name, a.Text("rename"));
                default:
                    if (a.TextOrNull("parent") is { } parent) rig = RigEditing.Reparent(rig, name, parent.Length == 0 ? null : parent);
                    var (head, tip) = RigEditing.Segment(rig, name);
                    var to = RigPoint(a, "head") ?? head;
                    // A bone whose start moves alone keeps its angle and length.
                    return RigEditing.PlaceBone(rig, name, to, RigPoint(a, "tip") ?? tip + to - head, keep);
            }
        }), [AssetPath(), Value("bone", "Bone name."), Value("action", "Add, Set, Remove or Rename. Default Set.", false), Value("parent", "Bone it hangs from. Empty for the top.", false),
            Vector("head", "Where the bone starts, as x and y.", false, 2), Vector("tip", "Where it ends.", false, 2),
            Flag("keepInPlace", "Set: leave the images and bones on it where they are. Default true.", false), Value("rename", "New name.", false)]),
        Sync("sprite_rig_part", "Add, change or remove a part of a .rig2d file: the sprite it shows, its bone, its place and its order.", false, a => EditRigAsset(a, rig =>
        {
            var name = a.Text("part");
            if (a.Flag("remove") == true) return RigEditing.RemovePart(rig, name);
            if (rig.FindPart(name) is null)
                rig = RigEditing.AddPart(rig, name, a.TextOrNull("bone") ?? rig.Bones[0].Name, a.TextOrNull("region"), RigPoint(a, "position") ?? Vector2.Zero, a.Number("rotation") ?? 0);
            else
            {
                // The place of an image is in the space of the bone it ends up on.
                if (a.TextOrNull("bone") is { } bone) rig = RigEditing.AttachPart(rig, name, bone);
                var (position, rotation) = (RigPoint(a, "position"), a.Number("rotation"));
                if ((a.TextOrNull("region") ?? (position is null && rotation is null ? null : RigEditing.SpriteOf(rig, name, a.TextOrNull("shows")).Key)) is { } region)
                    rig = RigEditing.SetSprite(rig, name, region, sprite => sprite with { Position = position ?? sprite.Position, Rotation = rotation ?? sprite.Rotation });
            }
            return RigEditing.SetPart(rig, name, part => part with
            {
                Name = a.TextOrNull("rename") ?? part.Name, Sprite = a.TextOrNull("shows") is { } shows ? shows.Length == 0 ? null : shows : part.Sprite, Order = a.Index("order") ?? part.Order,
            });
        }), [AssetPath(), Value("part", "Part name. A new name adds a part."), Value("bone", "Bone it hangs from. The images stay where they are.", false),
            Value("region", "Region of the texture to add to the part, or whose place to set.", false),
            Vector("position", "Where the pivot of the region is, or of the sprite shown at rest without one: in the space of the rig for a new part, of the bone otherwise.", false, 2), new Parameter("rotation", "number", "Degrees, counterclockwise.", false),
            Value("shows", "Sprite the part shows at rest. Empty for none.", false), new Parameter("order", "integer", "Higher is in front.", false), Value("rename", "New name.", false), Flag("remove", "Remove the part.", false)]),
        Sync("sprite_rig_mesh", "Make, change or remove the mesh of a sprite of a part, and share its vertices among the bones.", false, a =>
        {
            var key = a.Text("asset");
            return EditRigAsset(a, rig =>
            {
                var part = a.Text("part");
                var shown = RigEditing.SpriteOf(rig, part, a.TextOrNull("sprite"));
                var action = Choice(a, "action", RigMeshAction.Generate);
                if (action == RigMeshAction.Remove) return rig.WithMesh(part, null, shown.Key);
                if (action is RigMeshAction.Generate or RigMeshAction.Rectangle or RigMeshAction.AutoWeights)
                {
                    if (rig.Texture is not { Length: > 0 } texture) throw new ArgumentException("The rig has no texture.");
                    var (mask, sheet) = RigEditing.Image(Assets, texture);
                    var (bones, falloff) = (a.Strings("bones") ?? [], a.Number("falloff") ?? 0);
                    if (action == RigMeshAction.Generate) return RigEditing.GenerateMesh(rig, part, shown.Key, mask, sheet, a.Number("spacing") ?? 16, a.Index("padding") ?? 2, bones, falloff);
                    if (action == RigMeshAction.Rectangle)
                    {
                        var region = shown.Region is { Length: > 0 } name ? sheet?.Find(name) ?? throw new ArgumentException($"The image has no region '{name}'.") : null;
                        rig = rig.WithMesh(part, RigMeshes.Rectangle(region?.Width ?? mask.Width, region?.Height ?? mask.Height, a.Index("columns") ?? 4, a.Index("rows") ?? 4), shown.Key);
                    }
                    return rig.AutoWeights(part, sheet, new(mask.Width, mask.Height), bones, falloff, shown.Key);
                }
                var mesh = shown.Mesh ?? throw new ArgumentException($"Sprite '{shown.Key}' of part '{part}' has no mesh.");
                Vector2 At() => RigPoint(a, "point") ?? throw new ArgumentException($"{action} needs a point.");
                int Vertex() => a.Index("vertex") ?? throw new ArgumentException($"{action} needs a vertex.");
                var next = action switch
                {
                    RigMeshAction.MoveVertex => RigEditing.MoveVertex(mesh, Vertex(), At()),
                    RigMeshAction.AddVertex => RigEditing.AddVertex(mesh, At()),
                    RigMeshAction.RemoveVertex => RigEditing.RemoveVertex(mesh, Vertex()),
                    _ => RigMeshes.Paint(mesh, rig.FindPart(part)!.Bone, rig.Bones[RigEditing.BoneIndex(rig, a.Text("bone"))].Name, At(), a.Number("radius") ?? 16, a.Number("strength") ?? 1, Choice(a, "brush", WeightBrush2D.Add)),
                };
                return ReferenceEquals(next, mesh) ? throw new ArgumentException("The mesh cannot change that way: a triangle would turn over.") : rig.WithMesh(part, next, shown.Key);
            });
        }, [AssetPath(), Value("part", "Part name."), Value("sprite", "Sprite of the part. Default: the one it shows at rest.", false),
            Value("action", $"{string.Join(", ", Enum.GetNames<RigMeshAction>())}. Default Generate: a mesh around the visible pixels, with automatic weights.", false),
            new Parameter("spacing", "number", "Generate: pixels between vertices. Default 16.", false), new Parameter("padding", "integer", "Generate: pixels around what is visible. Default 2.", false),
            new Parameter("columns", "integer", "Rectangle: default 4.", false), new Parameter("rows", "integer", "Rectangle: default 4.", false),
            new Parameter("bones", "array", "Bones that bend the mesh. Default: the bone of the part and those below it, up to the bones that carry other parts.", false, ElementType: "string"),
            new Parameter("falloff", "number", "World units over which the weights go from one bone to the next. Default: a third of the bones' length.", false),
            new Parameter("vertex", "integer", "Vertex number from 0.", false), Vector("point", "In pixels from the lower left corner of the region.", false, 2),
            Value("bone", "Paint: the bone.", false), Value("brush", "Paint: Add, Subtract or Smooth.", false), new Parameter("radius", "number", "Paint: pixels. Default 16.", false),
            new Parameter("strength", "number", "Paint: from 0 to 1. Default 1.", false)]),
        Sync("sprite_rig_key", "Set, remove or move keys of a clip of a .rig2d file, as its dopesheet does. A clip that is not there is added.", false, a => EditRigAsset(a, rig =>
        {
            var (clip, time) = (a.Text("clip"), a.Number("time") ?? 0);
            var action = Choice(a, "action", RigKeyAction.Set);
            if (rig.FindClip(clip) is null) rig = action == RigKeyAction.Set ? RigEditing.AddClip(rig, clip) : throw new ArgumentException($"The rig has no clip '{clip}'.");
            var (bone, part) = (a.TextOrNull("bone"), a.TextOrNull("part"));
            if (action != RigKeyAction.Set)
            {
                var keys = RigEditing.Rows(rig, rig.FindClip(clip)!).Where(row => bone is null && part is null || row.Row.Track is RigTrack.Sprite or RigTrack.Order ? part is null && bone is null || row.Row.Name == part : row.Row.Name == bone)
                    .SelectMany(row => row.Times.Where(each => MathF.Abs(each - time) <= RigEditing.SameTime).Select(each => (row.Row, each))).ToArray();
                if (keys.Length == 0) throw new ArgumentException(FormattableString.Invariant($"There is no key at {time} s."));
                return RigEditing.EditKeys(rig, clip, keys, action == RigKeyAction.Remove ? null : (a.Number("to") ?? throw new ArgumentException("Move needs to.")) - time);
            }
            if (a.Number("duration") is { } duration) rig = RigEditing.SetClip(rig, clip, found => found with { Duration = duration });
            if (a.Flag("loop") is { } loop) rig = RigEditing.SetClip(rig, clip, found => found with { Loop = loop });
            if (bone is not null)
            {
                var values = RigEditing.Values(RigEditing.Pose(rig, clip, time), RigEditing.BoneIndex(rig, bone));
                var tracks = new List<RigTrack>();
                if (a.Number("rotation") is { } angle) (values, _) = (values with { Angle = angle }, Add(RigTrack.Rotation));
                if (RigPoint(a, "position") is { } position) (values, _) = (values with { Position = position }, Add(RigTrack.Position));
                if (RigPoint(a, "scale") is { } scale) (values, _) = (values with { Scale = scale }, Add(RigTrack.Scale));
                if (tracks.Count == 0) tracks.Add(RigTrack.Rotation);
                rig = RigEditing.KeyBone(rig, clip, time, bone, values, tracks.ToArray());
                if (a.TextOrNull("ease") is not null)
                    rig = RigEditing.SetClip(rig, clip, found => found with { Bones = [.. found.Bones.Select(track => track.Bone == bone ? track with { Ease = Choice(a, "ease", RigEase2D.Smooth) } : track)] });

                bool Add(RigTrack track) { tracks.Add(track); return true; }
            }
            if (part is not null)
            {
                if (a.TextOrNull("sprite") is { } sprite) rig = RigEditing.KeySprite(rig, clip, time, part, sprite.Length == 0 ? null : sprite);
                if (a.Index("order") is { } order) rig = RigEditing.KeyOrder(rig, clip, time, part, order);
            }
            if (a.TextOrNull("event") is { Length: > 0 } marker) rig = RigEditing.AddEvent(rig, clip, time, marker);
            return rig;
        }), [AssetPath(), Value("clip", "Clip name."), Value("action", "Set, Remove or Move. Default Set.", false), new Parameter("time", "number", "Seconds. Default 0.", false),
            Value("bone", "Bone whose keys to change.", false), new Parameter("rotation", "number", "Degrees, in place of the bone's own angle.", false),
            Vector("position", "x and y, in place of the bone's own position.", false, 2), Vector("scale", "x and y.", false, 2), Value("ease", "Linear, Step or Smooth, for the whole track of the bone.", false),
            Value("part", "Part whose keys to change.", false), Value("sprite", "Sprite the part shows from then on. Empty for none.", false), new Parameter("order", "integer", "Drawing order of the part from then on.", false),
            Value("event", "Name of an event to add.", false), new Parameter("to", "number", "Move: the new time.", false),
            new Parameter("duration", "number", "Seconds the clip lasts at least.", false), Flag("loop", "Whether the clip repeats.", false)]),
        Change("sprite_rig_create", "Add a character to a scene: a node with a Sprite rig, its bones and an Animator that plays the first clip.", (scene, a) =>
        {
            var parent = a.IdOrNull("parentId") is { } id ? SceneEditing.Find(scene, id) : null;
            var node = RigEditing.Create(scene, Assets, parent, a.Text("asset"), RigPoint(a, "position") ?? Vector2.Zero, a.TextOrNull("name"));
            return SceneEditing.Describe(node);
        }, [AssetPath(), Vector("position", "x and y in the scene. Default 0, 0.", false, 2), Value("name", "Name of the node.", false), Parent()]),
        Change("sprite_rig_bones", "Add the bone nodes that a Sprite rig in a scene lacks, after its asset got new ones. With rest, also put all of them where the asset has them now.", (scene, a) =>
        {
            var node = SceneEditing.Find(scene, a.Id("nodeId"));
            var key = node.Components?.SpriteRig?.Rig ?? throw new ArgumentException($"'{node.Name}' has no Sprite rig with an asset.");
            var rig = node.Runtime.SpriteRig!;
            rig.Load(_ => Assets.ReadSpriteRig(key));
            return new { nodeId = node.Id, added = rig.CreateBones(), moved = a.Flag("rest") == true ? rig.ResetBones() : 0 };
        }, [NodeId(), Flag("rest", "Put every bone at rest, after the rest pose of the asset changed.", false)]),
    ];

    private object EditRigAsset(JsonElement a, Func<SpriteRigAsset, SpriteRigAsset> edit)
    {
        using var locked = project.Lock();
        var key = a.Text("asset");
        return SaveRig(key, edit(Assets.ReadSpriteRig(key)), overwrite: true);
    }

    private object SaveRig(string key, SpriteRigAsset rig, bool overwrite)
    {
        Assets.WriteSpriteRig(key, rig, overwrite);
        return RigInfo(key, rig, whole: false);
    }

    private object RigInfo(string key, SpriteRigAsset rig, bool whole)
    {
        var sheet = rig.Texture is { Length: > 0 } texture && File.Exists(Assets.TextureFile(texture)) ? Assets.ReadSprites(texture) : null;
        return new
        {
            asset = key,
            rig = whole ? JsonNode.Parse(rig.ToJson()) : null,
            bones = rig.Bones.Select(bone => RigEditing.Segment(rig, bone.Name) is var (head, tip) ? new { bone.Name, bone.Parent, head = new[] { head.X, head.Y }, tip = new[] { tip.X, tip.Y } } : null).ToArray(),
            parts = rig.Parts.Select(part => new { part.Name, part.Bone, shows = part.Sprite, sprites = part.Sprites.Select(sprite => new { name = sprite.Key, vertices = sprite.Mesh?.Vertices.Length ?? 0, bones = sprite.Mesh?.Weights.Select(weights => weights.Bone) }) }).ToArray(),
            clips = rig.Clips.Select(clip => new { clip.Name, clip.Loop, clip.Length }).ToArray(),
            problems = RigEditing.Problems(rig, sheet).ToArray(),
        };
    }

    private static Vector2? RigPoint(JsonElement a, string name) => a.Vector(name) is { } values ? ReadUv(values, name) : null;
}
