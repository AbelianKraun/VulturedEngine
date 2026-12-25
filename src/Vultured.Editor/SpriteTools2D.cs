using System.Numerics;
using System.Text.Json;

namespace Vultured.Editor;

/// <summary>The operations of the 2D editor workflow: what the 2D scene view, the Sprite slicer and the clip timeline do with the mouse.</summary>
internal sealed partial class EditorTools
{
    private enum SliceMode { None, Grid, Automatic, Regions }
    private enum ClipAction { Set, Insert, Remove, Move }

    private static readonly (string Name, int A, int B)[] SpriteHandles =
    [
        ("Left", -1, 0), ("Right", 1, 0), ("Bottom", 0, -1), ("Top", 0, 1),
        ("BottomLeft", -1, -1), ("BottomRight", 1, -1), ("TopLeft", -1, 1), ("TopRight", 1, 1),
    ];

    private Operation[] SpriteTools2D() =>
    [
        Sync("sprite_pick", "List the sprites and tilemaps under a point of the XY plane, the one drawn on top first, or those that touch a rectangle and do not surround it. Layers hidden or locked in the scene view are left out.", true, a =>
        {
            var scene = SpriteScene(a.Text("scene"));
            var state = new SceneViewFile(project).Read();
            var skip = a.Flag("all") == true ? (Func<string, bool>?)null : state.Skips;
            var camera = PlaneCamera();
            IEnumerable<Node> nodes;
            if (a.Vector("point") is { } at)
                nodes = SpriteEditing.PickAll(scene, camera, new Ray(new(ReadUv(at, "point"), camera.Position.Z), -Vector3.UnitZ), float.MaxValue, SpriteRectangle, skip);
            else
            {
                var corners = a.Vector("rectangle") is { Length: 4 } four ? four : throw new ArgumentException("Give a point [x, y] or a rectangle [x, y, x, y].");
                var (min, max) = (Vector2.Min(new(corners[0], corners[1]), new(corners[2], corners[3])), Vector2.Max(new(corners[0], corners[1]), new(corners[2], corners[3])));
                nodes = SpriteEditing.Drawn(scene, camera, SpriteRectangle, skip).Where(item => item.Tiles is null && Touches(item, min, max) && !SpriteEditing.Surrounds(item.Node, (item.Min, item.Size), min, max)).Select(item => item.Node).Distinct().Reverse();
            }
            return new { nodes = nodes.Select(node => new { nodeId = node.Id, node.Name, node.Components?.Sprite?.SortingLayer, node.Components?.Sprite?.OrderInLayer }).ToArray() };
        }, [Scene(), Vector("point", "x and y in the scene.", false, 2), Vector("rectangle", "Two opposite corners as x, y, x, y.", false, 4),
            Flag("all", "Include the layers that are hidden or locked in the scene view.", false)]),
        Sync("sprite_order_list", "List the visible sprites and tilemap layers from back to front, with their sorting layer and order.", true, a =>
        {
            var scene = SpriteScene(a.Text("scene"));
            return new
            {
                layers = scene.SortingLayers.Names,
                sprites = SpriteEditing.Drawn(scene, PlaneCamera(), _ => (Vector2.Zero, Vector2.Zero))
                    .Select(item => new { nodeId = item.Node.Id, item.Node.Name, sortingLayer = item.LayerName, orderInLayer = item.Order, tilemapLayer = item.Tiles?.Name }).ToArray(),
            };
        }, [Scene()]),
        Change("sprite_order", "Bring sprites forward or send them back within their sorting layer, or set their layer and order. A node without a sprite stands for the sprites below it.", (scene, a) =>
        {
            Sort(scene);
            var nodes = SpriteOrder.Targets(SpriteTargets(scene, a));
            if (nodes.Length == 0) throw new ArgumentException("None of the nodes has a Sprite or a Sprite rig.");
            var layer = a.TextOrNull("sortingLayer");
            if (layer is not null && !scene.SortingLayers.Contains(layer)) throw new ArgumentException($"There is no sorting layer '{layer}'. Choose {string.Join(", ", scene.SortingLayers.Names)}.");
            var order = a.Index("orderInLayer");
            if (order is < short.MinValue or > short.MaxValue) throw new ArgumentException($"orderInLayer goes from {short.MinValue} to {short.MaxValue}.");
            var move = a.TextOrNull("move") is null ? (SpriteOrderMove?)null : Choice(a, "move", SpriteOrderMove.Forward);
            if (move is null && layer is null && order is null) throw new ArgumentException("Give move, sortingLayer or orderInLayer.");
            if (layer is not null || order is not null)
                foreach (var node in nodes) SpriteOrder.Set(node, layer, (short?)order);
            if (move is { } to) SpriteOrder.Move(scene, nodes, to);
            return nodes.Select(node => new { nodeId = node.Id, sortingLayer = SpriteOrder.Of(node).Layer, orderInLayer = SpriteOrder.Of(node).Order }).ToArray();
        }, [.. Targets, Value("move", $"{string.Join(", ", Enum.GetNames<SpriteOrderMove>())}: past the next sprite of the layer, or past all of them.", false),
            Value("sortingLayer", "One of the project's sorting layers.", false), new Parameter("orderInLayer", "integer", "Higher values are in front.", false)]),
        Change("sprite_rect", "Move, resize, rotate or re-pivot a sprite as the Rect tool of the 2D scene view does. Resizing changes the scale of a simple sprite and the size of a sliced or tiled one.", (scene, a) =>
        {
            var node = SceneEditing.Find(scene, a.Id("nodeId"));
            if (node.Components?.Sprite is null) throw new ArgumentException($"'{node.Name}' has no Sprite.");
            _spriteImages.Clear();
            var box = SpriteRectangle(node) ?? throw new ArgumentException($"The sprite of '{node.Name}' has no image to measure.");
            var grid = SceneView2D.Grid(scene, node.Parent, Choice(a, "snap", SceneSnap2D.None), new SceneViewFile(project).Read().PixelsPerUnit ?? SceneView2D.PixelsPerUnit(scene));
            if (a.Vector("position") is { } position)
            {
                var to = ReadUv(position, "position");
                TransformGesture.SetWorldPose(node, new(grid?.Snap(to) ?? to, node.WorldMatrix.M43), TransformGesture.WorldRotation(node));
            }
            if (a.Vector("pivot") is { } pivot) new SpriteGesture(node, box).SetPivot(ReadUv(pivot, "pivot"));
            if (a.TextOrNull("handle") is { } name)
            {
                var handle = Array.Find(SpriteHandles, each => each.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (handle.Name is null) throw new ArgumentException($"handle is one of {string.Join(", ", SpriteHandles.Select(each => each.Name))}.");
                var to = ReadUv(a.Vector("to") ?? throw new ArgumentException("handle needs 'to', the point to drag it to."), "to");
                new SpriteGesture(node, SpriteRectangle(node)!.Value).Resize(handle.A, handle.B, grid?.Snap(to) ?? to);
            }
            if (a.Number("rotate") is { } degrees) new SpriteGesture(node, SpriteRectangle(node)!.Value).Rotate(degrees * (MathF.PI / 180));
            return SceneEditing.Describe(node);
        }, [NodeId(), Vector("position", "New x and y of the node in the scene.", false, 2),
            Value("handle", $"Side or corner to drag: {string.Join(", ", SpriteHandles.Select(each => each.Name))}.", false), Vector("to", "Where the handle goes, as x and y in the scene.", false, 2),
            new Parameter("rotate", "number", "Degrees to turn, counterclockwise.", false),
            Vector("pivot", "New pivot, from 0, 0 at the lower left of the image to 1, 1. The picture stays where it is.", false, 2),
            Value("snap", "Snap position and to: None, Pixel or Tile.", false)]),
        Change("sprite_create", "Add a sprite that shows an image or a region of it, or an animated sprite made from several images or regions, as dragging them into the scene view does. Several images are packed into an atlas beside them.", (scene, a) =>
        {
            var parent = a.IdOrNull("parentId") is { } id ? SceneEditing.Find(scene, id) : null;
            var at = a.Vector("position") is { } position ? ReadUv(position, "position") : Vector2.Zero;
            var density = a.Number("pixelsPerUnit") ?? SceneView2D.PixelsPerUnit(scene);
            var name = a.TextOrNull("name");
            var texture = a.TextOrNull("asset");
            SpriteCreation.Frames? frames = a.Strings("images") is { Length: > 0 } images ? SpriteCreation.FramesOf(Assets, images)
                : a.Strings("regions") is { Length: > 0 } regions ? new(texture ?? throw new ArgumentException("regions needs the asset that has them."), regions) : null;
            var node = frames is { } all
                ? SpriteCreation.Animated(scene, Assets, parent, all, at, density, a.Number("framesPerSecond") ?? 10, Choice(a, "loop", SpriteLoop.Loop), name)
                : SpriteCreation.Sprite(scene, Assets, parent, texture ?? throw new ArgumentException("Give an asset, or images for an animation."), a.TextOrNull("region"), at, density, name);
            node.Components!.Sprite!.Validate();
            return SceneEditing.Describe(node);
        }, [Value("asset", "Image or atlas, relative to Assets.", false), Value("region", "Region to show. Omit for the first one, or the whole image.", false),
            new Parameter("images", "array", "Two or more image files in Assets, the frames of an animation. They play in the order of their numbers.", false, ElementType: "string"),
            new Parameter("regions", "array", "Regions of asset, the frames of an animation in order.", false, ElementType: "string"),
            new Parameter("framesPerSecond", "number", "Default 10.", false), Value("loop", "Loop, Once or PingPong.", false), Vector("position", "x and y in the scene. Default 0, 0.", false, 2),
            new Parameter("pixelsPerUnit", "number", "Default: what most sprites of the scene use, or 100.", false), Value("name", "Name of the node, and of the clip.", false), Parent()]),
        Sync("sprite_slice", "Cut an image into regions: a grid, automatically around its opaque islands, or given rectangles. Clips of the image stay.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var image = SpriteSlicer.Source(Assets, key);
            var settings = Assets.ImportSettings(key);
            var old = settings.Sprites;
            var pivot = a.Vector("pivot") is { } point ? ReadUv(point, "pivot") : new Vector2(0.5f);
            var borders = a.Vector("borders") is { } edges ? edges.Length == 4 ? new Vector4(edges[0], edges[1], edges[2], edges[3]) : throw new ArgumentException("borders requires four numbers.") : Vector4.Zero;
            var prefix = a.TextOrNull("prefix") ?? Path.GetFileNameWithoutExtension(key) + "_";
            SpriteImport? sprites = Choice(a, "mode", SliceMode.Automatic) switch
            {
                SliceMode.None => null,
                SliceMode.Grid => (old ?? new()) with
                {
                    Regions = null, Aseprite = null, Prefix = prefix, Pivot = pivot, Borders = borders,
                    CellWidth = a.Index("cellWidth") ?? throw new ArgumentException("Grid needs cellWidth."), CellHeight = a.Index("cellHeight") ?? a.Index("cellWidth")!.Value,
                    OffsetX = a.Index("offsetX") ?? 0, OffsetY = a.Index("offsetY") ?? 0, SpacingX = a.Index("spacingX") ?? 0, SpacingY = a.Index("spacingY") ?? 0,
                    SkipEmpty = a.Flag("skipEmpty") ?? true,
                },
                SliceMode.Automatic => (old ?? new()) with
                {
                    Aseprite = null, Regions = [.. SpriteSlicer.Automatic(image, prefix, a.Index("alphaThreshold") ?? 0, a.Index("minimumSize") ?? 2, a.Index("gap") ?? 0)
                        .Select(region => SpriteSlicer.Fit(region with { Pivot = pivot, Borders = borders }, image.Width, image.Height))],
                },
                _ => (old ?? new()) with
                {
                    Aseprite = null, Regions = a.TryGetProperty("regions", out var list) ? list.Deserialize<SpriteRegion[]>(Workspace.Json) : throw new ArgumentException("Regions needs the regions."),
                },
            };
            if (sprites is { Regions.Length: 0 }) throw new ArgumentException("No island in the image is more opaque than alphaThreshold and at least minimumSize pixels wide or high.");
            // Refuses what does not fit in the image before anything is written.
            if (sprites is not null) SpriteSlicer.Regions(sprites, image);
            Assets.SetImportSettings(key, settings with { Sprites = sprites });
            return new { asset = key, image.Width, image.Height, regions = SpriteSlicer.Regions(Assets, key) };
        }, [AssetPath(), Value("mode", "Automatic, Grid, Regions or None. Default Automatic.", false), Value("prefix", "Start of the region names. Default: the image's name and an underscore.", false),
            new Parameter("cellWidth", "integer", "Grid cell in pixels.", false), new Parameter("cellHeight", "integer", "Default: the width.", false),
            new Parameter("offsetX", "integer", "Pixels before the first cell.", false), new Parameter("offsetY", "integer", "Pixels above the first cell.", false),
            new Parameter("spacingX", "integer", "Pixels between cells.", false), new Parameter("spacingY", "integer", "Pixels between rows.", false),
            Flag("skipEmpty", "Leave out transparent cells. Default true.", false),
            new Parameter("alphaThreshold", "integer", "Automatic: pixels with more alpha than this, from 0 to 255, belong to a sprite. Default 0.", false),
            new Parameter("minimumSize", "integer", "Automatic: islands smaller than this on both sides are left out. Default 2.", false),
            new Parameter("gap", "integer", "Automatic: islands closer than this many pixels become one region. Default 0.", false),
            Vector("pivot", "Pivot of every region. Default 0.5, 0.5.", false, 2), Vector("borders", "Nine-slice borders in pixels: left, top, right, bottom.", false, 4),
            new Parameter("regions", "array", "Regions: name, x, y, width, height, pivot {x, y} and borders {x, y, z, w}, in pixels from the top left.", false, ElementType: "object")]),
        Sync("sprite_region_set", "Add, change, rename or remove one region of an image, or set the pivot and borders of an image in an atlas. Clips follow a new name.", false, a =>
        {
            using var locked = project.Lock();
            var (key, name) = (a.Text("asset"), a.Text("region"));
            var atlas = ProjectAssets.IsAtlas(key);
            var regions = SpriteSlicer.Regions(Assets, key).ToList();
            var at = regions.FindIndex(region => region.Name == name);
            var rectangle = a.Vector("rectangle");
            var (rename, remove) = (a.TextOrNull("rename"), a.Flag("remove") == true);
            if (atlas && (rectangle is not null || rename is not null || remove)) throw new ArgumentException("The images of an atlas give its regions. Only their pivot and borders can be set.");
            if (at < 0 && (atlas || rectangle is null || remove)) throw new ArgumentException($"'{key}' has no region '{name}'. Give a rectangle to add it.");
            if (remove) regions.RemoveAt(at);
            else
            {
                var region = at < 0 ? new SpriteRegion(name, 0, 0, 1, 1) : regions[at];
                if (rectangle is { } r)
                    region = r.Length == 4 && r.All(value => value == MathF.Truncate(value)) ? region with { X = (int)r[0], Y = (int)r[1], Width = (int)r[2], Height = (int)r[3] }
                        : throw new ArgumentException("rectangle requires x, y, width and height in whole pixels.");
                if (a.Vector("pivot") is { } pivot) region = region with { Pivot = ReadUv(pivot, "pivot") };
                if (a.Vector("borders") is { } edges)
                    region = region with { Borders = edges.Length == 4 ? new(edges[0], edges[1], edges[2], edges[3]) : throw new ArgumentException("borders requires four numbers.") };
                if (rename is not null) region = region with { Name = rename };
                if (at < 0) regions.Add(region);
                else regions[at] = region;
            }
            if (!atlas)
            {
                var image = SpriteSlicer.Source(Assets, key);
                _ = new SpriteSheet(image.Width, image.Height, regions);
            }
            SpriteSlicer.Save(Assets, key, regions, rename is null ? null : new Dictionary<string, string> { [name] = rename });
            return new { asset = key, regions = SpriteSlicer.Regions(Assets, key) };
        }, [AssetPath(), Value("region", "Name of the region."), new Parameter("rectangle", "array", "x, y, width and height in pixels from the top left.", false, 4, "integer"),
            Vector("pivot", "From 0, 0 at the lower left to 1, 1.", false, 2), Vector("borders", "Nine-slice borders in pixels: left, top, right, bottom.", false, 4),
            Value("rename", "New name.", false), Flag("remove", "Remove the region.", false)]),
        Sync("sprite_clip_edit", "Set, insert, remove or move one frame of a flipbook clip, on the Sprite animator of a node or in the import settings of an image.", false, a =>
        {
            var (name, action, frame) = (a.Text("clip"), Choice(a, "action", ClipAction.Set), a.Index("frame") ?? 0);
            if (a.TextOrNull("asset") is { } key)
            {
                using var locked = project.Lock();
                var settings = Assets.ImportSettings(key);
                var sprites = settings.Sprites ?? throw new ArgumentException($"'{key}' is not cut into regions.");
                var clip = EditClip(sprites.Clips ?? [], name, action, frame, a);
                Assets.SetImportSettings(key, settings with { Sprites = sprites with { Clips = SpriteClipEditing.Replace(sprites.Clips!, clip) } });
                return new { asset = key, clip };
            }
            return project.Edit(a.Text("scene"), a.TextOrNull("expectedRevision"), scene =>
            {
                var node = SceneEditing.Find(scene, a.Id("nodeId"));
                var animator = node.Components?.SpriteAnimator ?? throw new ArgumentException($"'{node.Name}' has no Sprite animator.");
                var clip = EditClip(animator.Clips, name, action, frame, a);
                node.Components = node.Components with { SpriteAnimator = animator with { Clips = SpriteClipEditing.Replace(animator.Clips, clip) } };
                return new { nodeId = node.Id, clip };
            });
        }, [Value("clip", "Clip name."), Value("action", "Set, Insert, Remove or Move. Default Set.", false), new Parameter("frame", "integer", "Frame number from 0. Default 0.", false),
            Value("region", "Region the frame shows.", false), new Parameter("duration", "number", "Seconds the frame stays.", false),
            Value("event", "Event raised when the frame appears. Empty removes it.", false), new Parameter("to", "integer", "Move: the new number of the frame.", false),
            Scene(false), Value("nodeId", "Node with the Sprite animator.", false), Value("asset", "Image whose own clip to change, in place of scene and nodeId.", false),
            Value("expectedRevision", "Apply only to this revision from scene_inspect.", false)]),
        Sync("sprite_clip_sample", "Tell which frame, region and event a clip shows at a time, as scrubbing its timeline does.", true, a =>
        {
            var name = a.Text("clip");
            var clips = a.TextOrNull("asset") is { } key ? Assets.ReadSprites(key)?.Clips ?? []
                : SceneEditing.Find(project.Load(a.Text("scene")).Scene, a.Id("nodeId")).Components is { } components
                    ? (IReadOnlyList<SpriteClip>)[.. components.SpriteAnimator?.Clips ?? [], .. components.Sprite?.Texture is { } texture ? Assets.ReadSprites(texture)?.Clips ?? [] : []] : [];
            var clip = clips.FirstOrDefault(each => each.Name == name) ?? throw new ArgumentException($"There is no clip '{name}'.");
            var frame = SpriteClipEditing.At(clip, a.Number("time") ?? 0);
            return new { clip = clip.Name, length = SpriteClipEditing.Length(clip), frame, clip.Frames[frame].Region, clip.Frames[frame].Duration, clip.Frames[frame].Event, start = SpriteClipEditing.Start(clip, frame) };
        }, [Value("clip", "Clip name."), new Parameter("time", "number", "Seconds from the start. Default 0.", false), Scene(false), Value("nodeId", "Node with the Sprite animator.", false),
            Value("asset", "Image or atlas with the clip, in place of scene and nodeId.", false)]),
        Change("outline_2d_edit", "Move, insert or delete a point of a 2D collider (Polygon or Edge), a freeform 2D light or a polygon shadow caster, or set them all.", (scene, a) =>
        {
            var node = SceneEditing.Find(scene, a.Id("nodeId"));
            var action = Choice(a, "action", OutlineAction.Move);
            var values = a.Vector("point") is { } point ? [ReadUv(point, "point")]
                : a.TryGetProperty("points", out var list) ? list.EnumerateArray().Select(each => ReadUv([.. each.EnumerateArray().Select(value => value.GetSingle())], "Each point")).ToArray() : Array.Empty<Vector2>();
            var points = OutlineEditing.Edit(node, a.Text("component"), a.Index("collider") ?? 0, action, a.Index("index") ?? (action == OutlineAction.Set ? 0 : throw new ArgumentException($"{action} needs an index.")), values);
            return new { nodeId = node.Id, points = points.Select(each => new[] { each.X, each.Y }).ToArray() };
        }, [NodeId(), Value("component", "rigidBody2D, light2D or shadowCaster2D."), new Parameter("collider", "integer", "Which collider of the body. Default 0.", false),
            Value("action", "Move, Insert, Delete or Set. Default Move.", false), new Parameter("index", "integer", "Point number from 0. Insert puts the new point before it.", false),
            Vector("point", "x and y in the node's units.", false, 2), new Parameter("points", "array", "Set: every point as [x, y].", false, ElementType: "array")]),
    ];

    private static SpriteClip EditClip(SpriteClip[] clips, string name, ClipAction action, int frame, JsonElement a)
    {
        var clip = Array.Find(clips, each => each.Name == name) ?? throw new ArgumentException($"There is no clip '{name}' here. Add one with sprite_clip_strip or sprite_create.");
        if (frame < 0 || frame >= clip.Frames.Length + (action == ClipAction.Insert ? 1 : 0)) throw new ArgumentException($"The clip '{name}' has {clip.Frames.Length} frames, counted from 0.");
        if (action == ClipAction.Remove) return SpriteClipEditing.Remove(clip, frame);
        if (action == ClipAction.Move) return SpriteClipEditing.Move(clip, frame, a.Index("to") ?? throw new ArgumentException("Move needs 'to'."));
        // A new frame starts from the one before it.
        var value = action == ClipAction.Set ? clip.Frames[frame] : clip.Frames.Length == 0 ? new() : clip.Frames[Math.Max(0, frame - 1)] with { Event = null };
        value = value with { Region = a.TextOrNull("region") ?? value.Region, Duration = a.Number("duration") ?? value.Duration };
        if (a.TextOrNull("event") is { } marker) value = value with { Event = marker.Length == 0 ? null : marker };
        clip = action == ClipAction.Set ? SpriteClipEditing.With(clip, frame, value) : SpriteClipEditing.Insert(clip, frame, value);
        clip.Validate();
        return clip;
    }

    private Scene SpriteScene(string name)
    {
        _spriteImages.Clear();
        var scene = project.Load(name).Scene;
        Sort(scene);
        return scene;
    }

    private void Sort(Scene scene) => scene.SortingLayers = (project.Settings.Layers ?? ProjectLayers.Default).Sorting();

    private static Node[] SpriteTargets(Scene scene, JsonElement a) => a.Strings("nodeIds") is { Length: > 0 } ids
        ? [.. ids.Select(id => SceneEditing.Find(scene, Guid.TryParse(id, out var parsed) ? parsed : throw new ArgumentException($"'{id}' is not a node ID.")))]
        : [SceneEditing.Find(scene, a.Id("nodeId"))];

    private static Camera PlaneCamera()
    {
        var camera = new Camera { Position = new(0, 0, 10000) };
        camera.LookAt(Vector3.Zero);
        return camera;
    }

    /// <summary>The images of one operation. The next reads them again, because a server lives on while they change.</summary>
    private readonly Dictionary<string, (SpriteSheet? Sheet, Vector2 Pixels)> _spriteImages = [];

    /// <summary>The rectangle of a sprite, from the imported image because a scene file has no textures.</summary>
    private (Vector2 Min, Vector2 Size)? SpriteRectangle(Node node)
    {
        var settings = node.Components!.Sprite!;
        if (settings.Texture is not { Length: > 0 } key) return Sprite.Bounds(settings, null, Vector2.One, hasTexture: false);
        if (!File.Exists(Assets.TextureFile(key))) return null;
        if (!_spriteImages.TryGetValue(key, out var image))
        {
            using var stream = ((TextureAsset)Assets.LoadImported(key)).Open();
            var data = CookedTexture.ReadData(stream);
            _spriteImages[key] = image = (data.Sprites, data.Sprites is { } sheet ? new(sheet.Width, sheet.Height) : new(data.Width, data.Height));
        }
        var region = settings.Region is { Length: > 0 } name ? image.Sheet?.Find(name) : null;
        return Sprite.Bounds(settings, region, region is null ? image.Pixels : new(region.Width, region.Height), hasTexture: true);
    }

    /// <summary>Whether a drawn sprite, turned or not, meets a rectangle of the plane.</summary>
    private static bool Touches(DrawnSprite item, Vector2 min, Vector2 max)
    {
        var world = item.Node.WorldMatrix;
        Span<Vector2> corners = stackalloc Vector2[4];
        for (var index = 0; index < 4; index++)
        {
            var at = Vector3.Transform(new Vector3(item.Min + item.Size * new Vector2(index is 1 or 2 ? 1 : 0, index >> 1), 0), world);
            corners[index] = new(at.X, at.Y);
        }
        // Two convex shapes meet unless an edge direction of one of them separates them.
        return Overlap(Vector2.UnitX, corners) && Overlap(Vector2.UnitY, corners) && Overlap(corners[1] - corners[0], corners) && Overlap(corners[3] - corners[0], corners);

        bool Overlap(Vector2 axis, ReadOnlySpan<Vector2> shape)
        {
            var (low, high) = (float.PositiveInfinity, float.NegativeInfinity);
            foreach (var corner in shape) (low, high) = (MathF.Min(low, Vector2.Dot(corner, axis)), MathF.Max(high, Vector2.Dot(corner, axis)));
            var center = Vector2.Dot((min + max) / 2, axis);
            var reach = Vector2.Dot((max - min) / 2, Vector2.Abs(axis));
            return low <= center + reach && high >= center - reach;
        }
    }
}
