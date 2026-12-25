using System.Text.Json;
using Vultured.Splines;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Vultured.Editor;

internal sealed partial class EditorTools(Workspace project)
{
    private ProjectAssets Assets => new(project.Assets);
    private ScriptSources Scripts => new(project);
    private const string ScriptFile = "Path relative to the project, under Assets or Tests, including the .cs extension, e.g. Assets/Scripts/Rotate.cs.";

    /// <param name="Type">A type of JSON schema, or several, such as "string or integer".</param>
    private sealed record Parameter(string Name, string Type, string Description, bool Required = true, int? Length = null,
        string? ElementType = null);

    private sealed record Operation(Tool Schema, Func<JsonElement, CancellationToken, Task<object>> Run)
    {
        /// <summary>What the operation does to a scene, for one that edits a scene file.</summary>
        public Func<Scene, JsonElement, object>? Edit { get; init; }
    }

    private Operation[]? _catalog;

    private Operation[] Catalog => _catalog ??=
    [
        Sync("project_info", "Read project metadata and list scenes.", true, _ =>
            new { project = project.Settings, directory = project.PathOnDisk, scenes = project.ListScenes() }),
        .. ProjectTemplateTools(),
        .. PlayTools(),
        Sync("project_configure", "Save the launch window size, MSAA and VSync of the editor and exported player, and the window mode, frame-rate cap and minimum size of the player. sceneView2D makes the editor's scene view start in its 2D mode.", false, a =>
        {
            var settings = project.UpdateWindow(window => window with
            {
                Width = a.Index("width") ?? window.Width, Height = a.Index("height") ?? window.Height,
                Samples = a.Index("samples") ?? window.Samples, VSync = a.Flag("vsync") ?? window.VSync,
                Mode = Choice(a, "mode", window.Mode),
                FrameRateCap = a.Index("frameRateCap") ?? window.FrameRateCap,
                MinimumWidth = a.Index("minimumWidth") ?? window.MinimumWidth, MinimumHeight = a.Index("minimumHeight") ?? window.MinimumHeight,
            });
            return a.Flag("sceneView2D") is { } flat ? project.UpdateSceneView2D(flat) : settings;
        }, [new Parameter("width", "integer", "Window width in logical pixels.", false),
                new Parameter("height", "integer", "Window height in logical pixels.", false),
                new Parameter("samples", "integer", "MSAA sample count: 1, 2, 4 or 8.", false),
                Flag("vsync", "Wait for the display before presenting.", false),
                Value("mode", "How the player starts: Windowed, Borderless or Exclusive.", false),
                new Parameter("frameRateCap", "integer", "Most frames per second, or 0 for no limit.", false),
                new Parameter("minimumWidth", "integer", "Smallest window width the player can choose, or 0 for none.", false),
                new Parameter("minimumHeight", "integer", "Smallest window height the player can choose, or 0 for none.", false),
                Flag("sceneView2D", "Start the editor's scene view in its 2D mode.", false)]),
        Sync("project_layers_set", "Set the names, tags and optional symmetrical collision masks for the 32 project layers.", false, a =>
        {
            var layers = a.GetProperty("settings").Deserialize<ProjectLayers>(Workspace.Json) ?? throw new ArgumentException("Expected layer settings.");
            return project.UpdateLayers(a.GetProperty("settings").TryGetProperty("sortingLayers", out _) ? layers
                : layers with { SortingLayers = project.Settings.Layers?.SortingLayers });
        }, [new Parameter("settings", "object", "Layer names, tags, and optionally 32 unsigned collisionMasks and the sortingLayers of sprites, from back to front.")]),
        .. MixerTools(),
        .. PlayerOptionTools(),
        .. QualityTools(),
        .. WebTools(),
        .. SpriteTools(),
        .. SpriteTools2D(),
        .. RigTools(),
        .. TilemapTools(),
        Change("node_labels_set", "Set the render layer mask or tag. Use an empty string to clear a tag.", (scene, a) =>
        {
            var node = SceneEditing.Find(scene, a.Id("nodeId"));
            if (a.TryGetProperty("layerMask", out var mask)) node.LayerMask = mask.GetUInt32();
            if (a.TryGetProperty("tag", out var value))
            {
                var tag = value.GetString();
                if (tag == "") tag = null;
                if (tag is not null && !(project.Settings.Layers ?? ProjectLayers.Default).Tags.Contains(tag, StringComparer.Ordinal))
                    throw new ArgumentException($"Unknown project tag '{tag}'.");
                node.Tag = tag;
            }
            return SceneEditing.Describe(node);
        }, [NodeId(), new Parameter("layerMask", "integer", "Unsigned render layer bits.", false),
            new Parameter("tag", "string", "Project tag. Use an empty string to clear it.", false)]),
        Sync("scene_create", "Create a scene with a new root. Optionally add a starter cube and ground.", false, a =>
            Summary(project.CreateScene(a.Text("scene"), a.Flag("demo") ?? false)),
            [Scene(), Flag("demo", "Populate the scene with starter geometry.", false)]),
        Sync("scene_import", "Import an existing Vultured scene JSON from a local file.", false, a =>
            Summary(project.ImportScene(a.Text("source"), a.Text("scene"))),
            [Scene(), Value("source", "Local path to an Vultured scene JSON file.")]),
        Sync("scene_inspect", "Read stable node IDs, parent relationships, transforms, attached scripts and scene revision.", true,
            a => Summary(project.Load(a.Text("scene"), a.Strings("additive") ?? [])), [Scene(), Additive()]),
        Sync("scene_set_startup", "Set the default scene for edit, play and build.", false,
            a => project.SetStartup(a.Text("scene")), [Scene()]),
        Change("node_add", "Add an empty object or a primitive beneath a parent.", (scene, a) =>
            SceneEditing.Describe(SceneEditing.Add(scene, a.IdOrNull("parentId"), a.TextOrNull("primitive") ?? "Empty", a.TextOrNull("name"))),
            [Value("primitive", "Empty, Cube, Sphere, Plane, Cylinder, Cone, Capsule, Point light, Spot light, Area light, Directional light, 2D point light, 2D spot light, 2D global light, 2D freeform light, 2D sprite light, Camera, Sprite or Tilemap.", false),
             Parent(), Value("name", "Display name.", false)]),
        Change("node_update", "Change any combination of name, visibility and local transform.", (scene, a) =>
            SceneEditing.Describe(SceneEditing.Update(scene, a.Id("nodeId"), a.TextOrNull("name"), a.Flag("visible"),
                a.Vector("position"), a.Vector("rotation"), a.Vector("scale"))),
            [NodeId(), Value("name", "Display name.", false), Flag("visible", "Render the node and its children.", false),
             Vector("position", "Local position [x,y,z].", false), Vector("rotation", "Quaternion [x,y,z,w].", false, 4),
             Vector("scale", "Local scale [x,y,z].", false)]),
        Change("nodes_transform", "Transform selected subtrees together about their average world-space origin.",
            (scene, a) =>
            {
                var ids = a.Strings("nodeIds")!.Select(Guid.Parse).Distinct().ToArray();
                if (ids.Length == 0) throw new ArgumentException("Select at least one node.");
                var nodes = ids.Select(id => SceneEditing.Find(scene, id)).ToArray();
                var roots = EditorSelection.Roots(nodes, ids.ToHashSet()).ToArray();
                var tool = a.Text("tool").ToLowerInvariant() switch
                {
                    "move" => TransformTool.Move,
                    "rotate" => TransformTool.Rotate,
                    "scale" => TransformTool.Scale,
                    _ => throw new ArgumentException("tool must be move, rotate or scale."),
                };
                var axis = a.Text("axis").ToLowerInvariant() switch
                {
                    "x" => System.Numerics.Vector3.UnitX,
                    "y" => System.Numerics.Vector3.UnitY,
                    "z" => System.Numerics.Vector3.UnitZ,
                    _ => throw new ArgumentException("axis must be X, Y or Z."),
                };
                if (a.Flag("local") == true)
                    axis = System.Numerics.Vector3.Transform(axis, TransformGesture.WorldRotation(nodes[^1]));
                var amount = a.Number("amount") ?? throw new ArgumentException("Expected an amount.");
                if (!float.IsFinite(amount)) throw new ArgumentException("amount must be finite.");
                if (tool == TransformTool.Rotate) amount *= ScenePresentationEditing.ToRadians;
                new TransformGesture(roots, TransformGesture.Pivot(roots), axis, tool).Apply(amount);
                return nodes.Select(SceneEditing.Describe).ToArray();
            }, [new Parameter("nodeIds", "array", "Selected node IDs. The last unique ID supplies the local axes.", ElementType: "string"),
                Value("tool", "Move, rotate or scale."), Value("axis", "X, Y or Z."),
                new Parameter("amount", "number", "Translation in world units, rotation in degrees, or change in scale factor (0.25 gives 1.25)."),
                Flag("local", "Use the last selected node's local axes.", false)]),
        Sync("scene_view_bookmarks", "Read the four saved scene camera bookmarks.", true, a =>
        {
            var scene = project.Load(a.Text("scene")).Name;
            return new { scene, slots = SceneViewBookmarks.Read(project, scene) };
        }, [Scene()]),
        Sync("scene_view", "Read or set what the editor's scene view shows: a debug view, the App view while editing, the camera preview, and the 2D mode with its grids, snapping, sorting layers and physics overlay. An open editor follows within a quarter of a second.", false, a =>
        {
            var file = new SceneViewFile(project);
            var saved = file.Read();
            var state = saved with
            {
                DebugView = a.TextOrNull("debugView") is { } debugView ? DebugViews.Parse(debugView) : saved.DebugView,
                AppView = a.Flag("appView") ?? saved.AppView,
                CameraPreview = a.Flag("cameraPreview") ?? saved.CameraPreview,
                PinnedCamera = a.TextOrNull("pinnedCamera") is not { } pinned ? saved.PinnedCamera
                    : pinned.Length == 0 ? null
                    : Guid.TryParse(pinned, out var id) ? id : throw new ArgumentException("pinnedCamera needs a node UUID, or an empty string to unpin."),
                PreviewWidth = a.Number("previewWidth") is not { } width ? saved.PreviewWidth
                    : width is >= SceneViewState.MinimumPreviewWidth and <= SceneViewState.MaximumPreviewWidth ? width
                    : throw new ArgumentException($"previewWidth goes from {SceneViewState.MinimumPreviewWidth} to {SceneViewState.MaximumPreviewWidth}."),
                Mode2D = (a.TryGetProperty("mode2D", out var on) && on.ValueKind is JsonValueKind.True or JsonValueKind.False ? on.GetBoolean() ? "on" : "off" : a.TextOrNull("mode2D")) is not { } mode ? saved.Mode2D : mode.ToLowerInvariant() switch
                {
                    "on" => true, "off" => false, "project" => null, _ => throw new ArgumentException("mode2D is On, Off or Project."),
                },
                PixelsPerUnit = a.Number("pixelsPerUnit") is not { } density ? saved.PixelsPerUnit
                    : density == 0 ? null : density is > 0 and < 100000 ? density : throw new ArgumentException("pixelsPerUnit is a positive number, or 0 to follow the scene."),
                Snap2D = Choice(a, "snap2D", saved.Snap2D), PixelGrid = a.Flag("pixelGrid") ?? saved.PixelGrid, TileGrid = a.Flag("tileGrid") ?? saved.TileGrid,
                SortingLabels = a.Flag("sortingLabels") ?? saved.SortingLabels, Physics2D = a.Flag("physics2D") ?? saved.Physics2D,
                HiddenLayers = SortingNames(a, "hiddenLayers", saved.HiddenLayers), LockedLayers = SortingNames(a, "lockedLayers", saved.LockedLayers),
            };
            if (state != saved) file.Write(state);
            return new { sceneView = state, mode2D = state.Mode2D ?? project.Settings.SceneView2D ?? false, sortingLayers = (project.Settings.Layers ?? ProjectLayers.Default).Sorting().Names, debugViews = Enum.GetNames<DebugView>() };
        }, [Value("debugView", $"One of {DebugViews.Names}.", false),
            Flag("appView", "Show the App view, with the main camera's picture, beside the scene view while editing.", false),
            Flag("cameraPreview", "Show the selected camera's picture in the corner of the scene view.", false),
            Value("pinnedCamera", "UUID of the camera node whose preview stays when the selection changes. Empty unpins it.", false),
            new Parameter("previewWidth", "number", "Width of the camera preview in points.", false),
            new Parameter("mode2D", "string or boolean", "On, Off or Project, or true or false: an orthographic view locked to the XY plane. Project follows project_configure sceneView2D.", false),
            new Parameter("pixelsPerUnit", "number", "Pixels per unit of the 2D zoom and pixel grid. 0 follows the sprites of the scene.", false),
            Value("snap2D", "What moves and points snap to in the 2D mode: None, Pixel or Tile.", false),
            Flag("pixelGrid", "Draw the image pixels when zoomed in.", false), Flag("tileGrid", "Draw the cells of the tilemap.", false),
            Flag("sortingLabels", "Show sorting layers and orders in the hierarchy.", false), Flag("physics2D", "Draw 2D bodies, joints and contacts over the scene view.", false),
            new Parameter("hiddenLayers", "array", "Sorting layers the scene view does not draw. An empty list shows all.", false, ElementType: "string"),
            new Parameter("lockedLayers", "array", "Sorting layers a click does not select. An empty list unlocks all.", false, ElementType: "string")]),
        Change("node_reparent", "Move a node in the hierarchy while preserving its local transform.", (scene, a) =>
            SceneEditing.Describe(SceneEditing.Reparent(scene, a.Id("nodeId"), a.IdOrNull("parentId"))),
            [NodeId(), Parent()]),
        Change("node_duplicate", "Copy a node and its descendants with new IDs next to the original; references inside the copy follow it.",
            (scene, a) => SceneEditing.Describe(NodeClipboard.Duplicate(scene, a.Id("nodeId"))), [NodeId()]),
        Change("node_remove","Delete a node and its descendants.", (scene, a) =>
            new { removed = SceneEditing.Remove(scene, a.Id("nodeId")).Id }, [NodeId()], destructive: true),
        Change("camera_set", "Move the main camera node (creating one if the scene has none) and aim it at a world-space target.", (scene, a) =>
        {
            SceneEditing.SetCamera(scene, SceneEditing.Vector(a.Vector("position")!, "position"),
                SceneEditing.Vector(a.Vector("target")!, "target"));
            return CameraInfo(scene.MainCamera);
        }, [Vector("position", "World position [x,y,z]."), Vector("target", "World target [x,y,z].")]),
        .. RecoveryTools(),
        .. SaveTools(),
        .. PresentationTools(),
        .. CameraTools(),
        .. ComponentTools(),
        .. ColliderTools(),
        .. PlacementTools(),
        .. ModelExportTools(),
        .. HitboxTools(),
        .. BreakableTools(),
        .. RagdollTools(), .. AvatarTools(),
        .. FaceTools(),
        .. AnimatorControllerTools(),
        .. LogicTools(),
        .. TerrainTools(),
        .. TerrainEditLayerTools(),
        .. SurfaceTools(),
        .. WeatherTools(), .. StoryTools(),
        Change("physics_2d_set", "Set the scene's gravity for Rigid body 2D and Character 2D objects, and return it.", (scene, args) =>
        {
            if (args.Vector("gravity") is { } gravity)
            {
                if (gravity.Length != 2 || !gravity.All(float.IsFinite)) throw new ArgumentException("gravity needs two finite values.");
                scene.Gravity2D = new(gravity[0], gravity[1]);
            }
            return new { gravity = new[] { scene.Gravity2D.X, scene.Gravity2D.Y } };
        }, [Vector("gravity", "Acceleration [x,y] in m/s²; [0,0] for games seen from above.", false, 2)]),
        Sync("physics_query_defaults", "Read defaults for a PhysX ray, sweep, overlap or closest-point query.", true, _ =>
            new { query = new PhysicsQuery(), kinds = Enum.GetNames<PhysicsQueryKind>() }),
        Sync("physics_query", "Query the authored PhysX colliders without rendering or advancing simulation.", true, args =>
        {
            var scene = project.Load(args.Text("scene")).Scene;
            var query = args.GetProperty("query").Deserialize<PhysicsQuery>(Workspace.Json)
                ?? throw new ArgumentException("Expected a query object.");
            return new PhysicsQueries(Assets).Run(scene, query);
        }, [Scene(), new Parameter("query", "object", "Physics query settings from physics_query_defaults.")]),
        Change("surface_paint", "Paint a sample or a UV stroke on a node carrying the paint component.", (scene, args) =>
        {
            var node = SceneEditing.Find(scene, args.Id("nodeId"));
            var to = ReadUv(args.Vector("to")!, "to");
            var from = args.Vector("from") is { } start ? ReadUv(start, "from") : to;
            var color = args.Vector("color") ?? [1, 0.3f, 0.1f, 1];
            if (color.Length != 4) throw new ArgumentException("color needs four linear RGBA values.");
            var blend = args.TextOrNull("blend")?.ToLowerInvariant() switch
            {
                null or "normal" => PaintBlendMode.Normal,
                "additive" => PaintBlendMode.Additive,
                "multiply" => PaintBlendMode.Multiply,
                "erase" => PaintBlendMode.Erase,
                _ => throw new ArgumentException("blend must be Normal, Additive, Multiply or Erase."),
            };
            TexturePainting.Append(node, new TextureStroke(from, to, args.Number("radius") ?? 12,
                args.Number("hardness") ?? 0.65f, args.Number("opacity") ?? 0.9f,
                new System.Numerics.Vector4(color[0], color[1], color[2], color[3]), blend, Continue: from != to));
            return SceneEditing.Describe(node);
        }, [NodeId(), Vector("to", "Destination UV [u,v].", length: 2), Vector("from", "Optional starting UV [u,v].", false, 2),
            Number("radius", "Radius in texels."), Number("hardness", "Hardness from 0 to 1."), Number("opacity", "Opacity from 0 to 1."),
            Vector("color", "Linear RGBA.", false, 4), Value("blend", "Normal, Additive, Multiply or Erase.", false)]),
        Sync("scene_raycast", "Query authored triangles, UVs and bounds with a world-space ray, without a GPU.", true, args =>
        {
            var scene = project.Load(args.Text("scene")).Scene;
            var origin = SceneEditing.Vector(args.Vector("origin")!, "origin");
            var direction = SceneEditing.Vector(args.Vector("direction")!, "direction");
            var precision = args.TextOrNull("precision")?.ToLowerInvariant() switch
            {
                null or "triangles" => RaycastPrecision.Triangles,
                "box" => RaycastPrecision.BoundingBox,
                "sphere" => RaycastPrecision.BoundingSphere,
                _ => throw new ArgumentException("precision must be triangles, box or sphere."),
            };
            return new SceneRays(Assets).Cast(scene, new Ray(origin, direction), precision,
                args.Number("maxDistance") ?? 100000, args.Flag("cullBackFaces") ?? false, args.Flag("all") ?? false);
        }, [Scene(), Vector("origin", "World ray origin."), Vector("direction", "World ray direction."),
            Value("precision", "triangles, box or sphere.", false), Number("maxDistance", "Maximum distance in world units."),
            Flag("cullBackFaces", "Skip backfaces in triangle queries.", false), Flag("all", "Return all hits in distance order.", false)]),
        Sync("spline_sample", "Query the authored spline length and world-space frame at a distance.", true, args =>
        {
            var scene = project.Load(args.Text("scene")).Scene;
            var node = SceneEditing.Find(scene, args.Id("nodeId"));
            var spline = ScenePaths.Curve(node.Components?.Path ?? throw new ArgumentException("The selected node has no spline."));
            var distance = args.Number("distance") ?? 0;
            var frame = spline.GetFrameAtDistance(distance);
            return new
            {
                spline.Length, spline.SegmentCount, position = SceneEditing.Components(System.Numerics.Vector3.Transform(frame.Position, node.WorldMatrix)),
                tangent = SceneEditing.Components(System.Numerics.Vector3.Normalize(System.Numerics.Vector3.TransformNormal(frame.Tangent, node.WorldMatrix))),
                frame.Scale,
            };
        }, [Scene(), NodeId(), Number("distance", "Distance in spline-local metres.")]),
        .. AssetTools(),
        Sync("asset_list", "List project assets by type.", true, _ => new
        {
            files = Assets.ListFiles(), models = Assets.ListModels(), images = Assets.ListImages(),
            videos = Assets.ListFiles().Where(ProjectAssets.IsVideo).ToArray(),
            audio = Assets.ListAudio(), materials = Assets.ListMaterials(), prefabs = Assets.ListPrefabs(), presets = Assets.ListPresets(),
            shaders = Assets.ListShaders(),
            lightProfiles = LightProfile.BuiltInKeys.Concat(Assets.ListLightProfiles()).ToArray(),
        }),
        Sync("asset_import", "Import a glTF, GLB or OBJ model into Assets.", false, a =>
        {
            using var locked = project.Lock();
            return new { asset = Assets.Import(a.Text("source"), a.TextOrNull("name")) };
        }, [Value("source", "Local path to a .gltf, .glb or .obj file."), Value("name", "Asset name without its extension.", false)]),
        Sync("asset_import_image", "Validate and copy an LDR texture or Radiance HDR skybox into Assets.", false, a =>
        {
            using var locked = project.Lock();
            return new { asset = Assets.ImportImage(a.Text("source"), a.TextOrNull("name")) };
        }, [Value("source", "Local path to an image."), Value("name", "Asset name without extension.", false)]),
        Sync("asset_import_audio", "Validate and copy a 16-bit PCM WAV file into Assets.", false, a =>
        {
            using var locked = project.Lock();
            return new { asset = Assets.ImportAudio(a.Text("source"), a.TextOrNull("name")) };
        }, [Value("source", "Local path to a mono or stereo WAV file."), Value("name", "Asset name without extension.", false)]),
        Sync("asset_import_light_profile", "Validate and copy an IES (LM-63) photometric file into Assets, for the profile of point and spot lights.", false, a =>
        {
            using var locked = project.Lock();
            return new { asset = Assets.ImportLightProfile(a.Text("source"), a.TextOrNull("name")) };
        }, [Value("source", "Local path to an .ies file."), Value("name", "Asset name without extension.", false)]),
        Sync("light_profile_read", "Read a light profile: its luminaire, candela peak, lumens, beam and field angles, and header keywords.", true, a =>
            LightProfileEditing.Describe(Assets.ReadLightProfile(a.Text("asset"))),
            [Value("asset", "Path of an .ies file relative to Assets, or a built-in key such as builtin:NarrowSpot.")]),
        Sync("asset_model_inspect", "Read imported model contents, including skeletons and animation clip indices.", true, a =>
        {
            var model = Assets.Read(a.Text("asset"));
            return new
            {
                model.Name, nodes = model.Nodes.Count, nodeNames = model.Nodes.Select(node => node.Name).ToArray(), meshes = model.Meshes.Count, materials = model.Materials.Count,
                skeletons = model.Skins.Select(skin => new { skin.Name, joints = skin.Joints.Count }).ToArray(),
                clips = model.Animations.Select((clip, index) => new { clip.Name, index, clip.Duration, clip.Events }).ToArray(),
            };
        }, [Value("asset", "Model path relative to Assets.")]),
        Change("asset_instantiate", "Add an imported model to a scene as nodes with Mesh Renderers. Animated and skinned models also get an Animator.", (scene, a) =>
            SceneEditing.Describe(Assets.Instantiate(scene, a.Text("asset"), a.IdOrNull("parentId"))),
            [Value("asset", "Model path relative to Assets."), Parent()]),
        Sync("script_list", "List project C# source files under Assets, relative to the project.", true, _ => new { scripts = Scripts.List() }),
        Sync("script_create", "Generate a C# Behaviour template with a rotating example.", false, a =>
            Scripts.Create(a.Text("name"), a.TextOrNull("folder") ?? ScriptSources.DefaultFolder),
            [Value("name", "PascalCase C# type name, also the file name."),
                Value("folder", "Project folder under Assets, e.g. Assets/Scripts/Gameplay or Assets/Enemies/Zombie. Defaults to Assets/Scripts.", false)]),
        Sync("script_move", "Move or rename a C# source file between folders of Assets. A rename also renames the class, and the type in the saved scenes and prefabs that use it. namedIn lists the scripts that still have the old name.", false, a =>
        {
            var (from, file) = (Path.GetFileNameWithoutExtension(a.Text("file")), Scripts.Move(a.Text("file"), a.Text("destination")));
            return new { file, namedIn = Path.GetFileNameWithoutExtension(file) == from ? [] : Scripts.Naming(from) };
        },
            [Value("file", ScriptFile), Value("destination", "New path relative to the project, including the .cs extension.")]),
        Sync("script_delete", "Delete a C# source file.", false, a =>
        {
            Scripts.Delete(a.Text("file"));
            return new { deleted = a.Text("file") };
        }, [Value("file", ScriptFile)], destructive: true),
        Sync("script_read", "Read one project C# source file and its revision.", true, a =>
        {
            var file = a.Text("file");
            var source = Scripts.Read(file);
            return new { file, source, revision = Workspace.Revision(source) };
        },
            [Value("file", ScriptFile)]),
        Sync("script_write", "Write C# source under Assets, or a test of the game under Tests. Existing files require overwrite=true.", false, a =>
        {
            var file = a.Text("file");
            var revision = Scripts.Write(file, a.Text("source"), a.Flag("overwrite") ?? false, a.TextOrNull("expectedRevision"));
            return new { file, revision };
        }, [Value("file", ScriptFile), Value("source", "Complete C# source."),
            Flag("overwrite", "Replace an existing source file.", false),
            Value("expectedRevision", "Apply only to this revision from script_read.", false)], destructive: true),
        Async("script_compile", "Compile project C# sources and list attachable Behaviour types.", true, async (_, token) =>
        {
            var artifact = await Scripts.Compile(token);
            var assembly = new ScriptAssembly(artifact.Assembly);
            try { return new { assembly.Types, artifact.Diagnostics }; }
            finally { assembly.Unload(); }
        }),
        .. ScriptFieldTools(),
        .. ProblemOperations(),
        .. TestOperations(),
        .. SessionOperations(),
        Change("script_bind", "Attach or detach a compiled Behaviour type on a node.", (scene, a) =>
            SceneEditing.Describe(SceneEditing.Bind(scene, a.Id("nodeId"), a.Text("type"), a.Flag("attached") ?? true)),
            [NodeId(), Value("type", "Fully qualified C# type, e.g. MyGame.Rotate. The namespace is the scriptNamespace of the project settings, or Scripts without one."), Flag("attached", "False detaches the behaviour.", false)]),
        Sync("build_web_check", "Check saved scenes for WebGPU omissions and fallbacks without publishing.", true,
            a => new { warnings = BuildReport.Preflight(project, a.Strings("scenes")) },
            [new("scenes", "array", "Scene names. Defaults to saved build scenes.", false, ElementType: "string")]),
        Async("build_export", "Cook included scenes, export a standalone player and report asset sizes and compatibility.", false, (a, token) =>
        {
            var settings = project.Settings;
            var saved = settings.Build ?? new(Version: settings.ReleaseVersion);
            var scene = a.TextOrNull("scene");
            var options = saved with
            {
                Scenes = a.Strings("scenes") ?? (scene is null ? saved.Scenes : null),
                ExtraAssets = a.Strings("extraAssets") ?? saved.ExtraAssets,
                Additive = a.Strings("additive") ?? (scene is null ? saved.Additive : null),
                Name = a.TextOrNull("name") ?? saved.Name,
                Version = a.TextOrNull("version") ?? saved.Version,
                Icon = a.TextOrNull("icon") ?? saved.Icon,
                Company = a.TextOrNull("company") ?? saved.Company,
                BundleId = a.TextOrNull("bundleId") ?? saved.BundleId,
                Copyright = a.TextOrNull("copyright") ?? saved.Copyright,
                Description = a.TextOrNull("description") ?? saved.Description,
                Splash = a.TextOrNull("splash") ?? saved.Splash,
                Configuration = a.TextOrNull("configuration") ?? saved.Configuration,
                Runtime = a.TextOrNull("runtime") ?? saved.Runtime,
                TextureQuality = Choice(a, "textureQuality", saved.TextureQuality),
            };
            return BuildExport.Build(project, a.Text("output"), scene, token, options);
        }, [Value("output", "New output directory, absolute or relative to this project."), Scene(required: false), Additive(),
            new("scenes", "array", "Included scenes, in startup order.", false, ElementType: "string"),
            new("extraAssets", "array", "Assets opened by scripts, relative to Assets/.", false, ElementType: "string"),
            Value("name", "Product name.", false), Value("version", "Product version.", false),
            Value("company", "Company name.", false), Value("bundleId", "Reverse-DNS application identifier.", false),
            Value("copyright", "Copyright notice.", false), Value("description", "Product description.", false),
            Value("icon", "Application icon relative to Assets/.", false), Value("splash", "Startup splash image relative to Assets/.", false),
            Value("configuration", "Debug or Release.", false),
            Value("runtime", "Target .NET runtime identifier, including browser-wasm for WebGPU.", false),
            Value("textureQuality", "BC7 quality: Fast, Balanced or High.", false)]),
        Async("reflections_bake", "Take the pictures of a scene's reflection probes and store them with the scene. Requires a Vulkan display.", false,
            (a, token) => RenderCapture.BakeReflections(project, a.Text("scene"), a.TextOrNull("expectedRevision"), a.Flag("validation") ?? false, token),
            [Scene(), Flag("validation", "Enable Vulkan validation layers when available.", false),
                Value("expectedRevision", "Apply only to this revision from scene_inspect.", false)]),
        Async("render_capture", "Capture a PNG from the game or the editor at a deterministic frame, from the game's camera or from views of your own: a position, a scene camera, "
            + "or the angles around the whole scene or chosen nodes. Your own views show the scene without the game's UI, and never move the editor's scene view. Requires a Vulkan display.", false,
            (a, token) => RenderCapture.Run(project, a.TextOrNull("scene"), a.Text("output"), a.Index("frames") ?? 12,
                a.Flag("editor") ?? false, a.Flag("validation") ?? false, token, a.Strings("additive"),
                a.TextOrNull("debugView") is { } debugView ? DebugViews.Parse(debugView) : null,
                new(Place(a, "cameraPosition"), Place(a, "cameraTarget"), a.Strings("nodes"), a.TextOrNull("camera"), a.Strings("angles"),
                    a.Flag("contactSheet") ?? false, a.Flag("labels") ?? false, a.Flag("isolate") ?? false), a.TextOrNull("language")),
            [Value("output", "New .png path, absolute or relative to this project."), Scene(required: false), Additive(),
                new Parameter("frames", "integer", "Deterministic capture frame from 1 to 600.", false),
                Value("debugView", $"What to show in place of the lit picture: {DebugViews.Names}. Lit overrides one that a script sets. With editor, only the scene view shows it.", false),
                Value("language", "Language to show the game's strings in, such as de, or qps-ploc for made-up long texts. Defaults to the one the game starts in.", false),
                Vector("cameraPosition", "World position of the camera. Needs cameraTarget or nodes.", false),
                Vector("cameraTarget", "World point the camera at cameraPosition looks at. Defaults to the centre of nodes.", false),
                new Parameter("nodes", "array", "UUIDs or names of nodes to frame, such as the selection. Alone they give the perspective angle.", false, ElementType: "string"),
                Value("camera", "UUID or name of a node with a Camera or Virtual camera to look through.", false),
                new Parameter("angles", "array", $"Views around nodes, or around the whole scene: {CaptureView.Angles}. Several views give a file each, named like output with the view added.", false, ElementType: "string"),
                Flag("contactSheet", "Put every view in one picture, each with its name.", false),
                Flag("labels", "Draw the names and bounds of the objects on the picture, and return them.", false),
                Flag("isolate", "Draw only nodes, in the scene's light.", false),
                Flag("editor", "Include the editor UI.", false), Flag("validation", "Enable Vulkan validation layers when available.", false),
                Flag("includeImage", "Attach every picture of at most 8 MiB to the MCP reply.", false)]),
        Async("frame_capture", "Capture how the renderer draws one deterministic frame of a scene: its passes in order with GPU milliseconds, and their draw calls with pipeline, targets, mesh, "
            + "material, nodes, instances, triangles and why each was not batched with the one before. With output, also save an image of the frame as it is after a draw, "
            + "such as a depth, normal, shadow, reflection or bloom target or a bound texture. Requires a Vulkan display.", false,
            (a, token) => FrameCaptureCommand.Run(project, new(a.TextOrNull("scene") ?? project.Settings.StartupScene, a.Strings("additive") ?? [], a.Index("frames") ?? 12,
                a.Flag("validation") ?? false, "")
            {
                Language = a.TextOrNull("language"), DebugView = a.TextOrNull("debugView") is { } debugView ? DebugViews.Parse(debugView) : null,
                PassesOnly = a.Flag("passesOnly") ?? false, Output = a.TextOrNull("output"), Draw = a.Index("draw"), Pass = a.TextOrNull("pass"),
                Target = a.TextOrNull("target"), Texture = a.TextOrNull("texture"), Slice = a.Index("slice") ?? 0, Channel = Choice(a, "channel", PictureChannel.Rgb),
                Min = a.Number("min"), Max = a.Number("max"), Gamma = a.Flag("gamma"),
            }, token),
            [SceneOnly(), Additive(), new Parameter("frames", "integer", "Deterministic frame from 1 to 600 to stop the scene at.", false),
                Flag("passesOnly", "Leave out the draw calls, which can be thousands.", false),
                Value("output", "New .png path for an image of the frame, absolute or relative to this project.", false),
                new Parameter("draw", "integer", "Index of the draw to show the image after. Defaults to the last one that wrote it.", false),
                Value("pass", "Name of the pass to take the image from, such as Opaque or Shadow 0.", false),
                Value("target", "Name of the target to save, from images in the result. Defaults to the first of the draw.", false),
                Value("texture", "Name or slot of a texture bound for the draw to save in place of a target, such as Base colour.", false),
                new Parameter("slice", "integer", "Layer of an array or cube, or depth of a volume. Defaults to 0.", false),
                Value("channel", "What to save: Rgb, R, G, B or A. A single channel is grey.", false),
                new Parameter("min", "number", "Value to show black. Defaults to 0, and to the nearest depth in a depth target.", false),
                new Parameter("max", "number", "Value to show white. Defaults to 1, and to the farthest depth in a depth target.", false),
                Flag("gamma", "Encode the values for the screen. Defaults to true for colours that hold light.", false),
                Value("debugView", $"What to show in place of the lit picture: {DebugViews.Names}.", false),
                Value("language", "Language to show the game's strings in.", false),
                Flag("validation", "Enable Vulkan validation layers when available.", false)]),
    ];

    public Tool[] Schemas() => Catalog.Select(operation => operation.Schema).ToArray();

    public Task<object> Execute(string name, JsonElement arguments, CancellationToken token)
    {
        var operation = Catalog.FirstOrDefault(entry => entry.Schema.Name == name)
            ?? throw new ArgumentException($"Unknown operation '{name}'. Use 'tools' to list operations.");
        CheckArguments(operation, arguments);
        return operation.Run(arguments, token);
    }

    private static void CheckArguments(Operation operation, JsonElement arguments, string? implied = null)
    {
        var name = operation.Schema.Name;
        if (arguments.ValueKind != JsonValueKind.Object) throw new ArgumentException("Expected a JSON object.");
        var properties = operation.Schema.InputSchema.GetProperty("properties");
        foreach (var argument in arguments.EnumerateObject())
        {
            if (!properties.TryGetProperty(argument.Name, out var schema))
                throw new ArgumentException($"Unknown argument '{argument.Name}' for '{name}'.");
            if (argument.Value.ValueKind != JsonValueKind.Null) CheckType(argument.Name, argument.Value, schema);
        }
        foreach (var required in operation.Schema.InputSchema.GetProperty("required").EnumerateArray())
            if (required.GetString() != implied && (!arguments.TryGetProperty(required.GetString()!, out var value) || value.ValueKind == JsonValueKind.Null))
                throw new ArgumentException($"Missing argument '{required.GetString()}'.");
    }

    private static void CheckType(string argument, JsonElement value, JsonElement schema)
    {
        var types = schema.GetProperty("type");
        var expected = types.ValueKind == JsonValueKind.Array ? string.Join(" or ", types.EnumerateArray()) : types.GetString()!;
        if (!expected.Split(" or ").Any(type => IsOfType(value, type)))
            throw new ArgumentException($"Expected {(expected[0] is 'a' or 'i' or 'o' ? "an" : "a")} {expected} for '{argument}'.");
        if (expected != "array" || !schema.TryGetProperty("items", out var items)) return;
        var type = items.GetProperty("type").GetString()!;
        if (!value.EnumerateArray().All(item => IsOfType(item, type))) throw new ArgumentException($"Expected only {type} values in '{argument}'.");
    }

    private static bool IsOfType(JsonElement value, string type) => type switch
    {
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
        "number" => value.ValueKind == JsonValueKind.Number,
        "array" => value.ValueKind == JsonValueKind.Array,
        "object" => value.ValueKind == JsonValueKind.Object,
        _ => true,
    };

    public async Task Serve()
    {
        _ = project.Settings;
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "vultured-editor", Version = PortableUpdateInstaller.CurrentVersion.ToString(3) },
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = Schemas() }),
                CallToolHandler = async (request, token) =>
                {
                    try
                    {
                        var input = request.Params!;
                        var received = input.Arguments ?? new Dictionary<string, JsonElement>();
                        var arguments = JsonSerializer.SerializeToElement(received);
                        var value = await Execute(input.Name, arguments, token);
                        var result = JsonSerializer.SerializeToElement(value, Workspace.Json);
                        List<ContentBlock> content = [new TextContentBlock { Text = result.GetRawText() }];
                        if (value is RenderCaptureResult capture && arguments.Flag("includeImage") == true)
                            foreach (var image in capture.Images.Where(image => new FileInfo(image.Output).Length <= 8 * 1024 * 1024))
                                content.Add(ImageContentBlock.FromBytes(await File.ReadAllBytesAsync(image.Output, token), "image/png"));
                        // The protocol only allows an object there.
                        return new CallToolResult { StructuredContent = result.ValueKind == JsonValueKind.Object ? result : null, Content = content };
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = error.Message }] };
                    }
                },
            },
        };
        await using var server = McpServer.Create(new StdioServerTransport("vultured-editor"), options);
        await server.RunAsync();
    }

    private Operation Change(string name, string description, Func<Scene, JsonElement, object> edit,
        Parameter[] parameters, bool destructive = false) =>
        Sync(name, description, false, a => project.Edit(a.Text("scene"), a.TextOrNull("expectedRevision"), scene => MovesGround(name, scene, a) ? ScatterCarry.Around(scene, Assets, () => edit(scene, a)) : edit(scene, a)),
            [Scene(), .. parameters, Value("expectedRevision", "Apply only to this revision from scene_inspect.", false)], destructive) with { Edit = edit };

    private static Operation Sync(string name, string description, bool readOnly, Func<JsonElement, object> run,
        Parameter[]? parameters = null, bool destructive = false) =>
        Async(name, description, readOnly, (a, _) => Task.FromResult(run(a)), parameters, destructive);

    private static Operation Async(string name, string description, bool readOnly, Func<JsonElement, CancellationToken, Task<object>> run,
        Parameter[]? parameters = null, bool destructive = false)
    {
        parameters ??= [];
        return new(new Tool
        {
            Name = name,
            Description = description,
            Annotations = new ToolAnnotations { ReadOnlyHint = readOnly, DestructiveHint = destructive, OpenWorldHint = false },
            InputSchema = JsonSerializer.SerializeToElement(new
            {
                type = "object",
                properties = parameters.ToDictionary(p => p.Name, ParameterSchema),
                required = parameters.Where(p => p.Required).Select(p => p.Name).ToArray(),
                additionalProperties = false,
            }),
        }, run);
    }

    private static Dictionary<string, object> ParameterSchema(Parameter parameter)
    {
        var schema = new Dictionary<string, object> { ["type"] = parameter.Type.Split(" or ") is { Length: > 1 } types ? types : parameter.Type, ["description"] = parameter.Description };
        if (parameter.ElementType is { } elementType) schema["items"] = new { type = elementType };
        if (parameter.Length is { } length) schema["minItems"] = schema["maxItems"] = length;
        return schema;
    }

    private static Parameter Value(string name, string description, bool required = true) => new(name, "string", description, required);
    private static T Choice<T>(JsonElement args, string name, T current) where T : struct, Enum =>
        args.TextOrNull(name) is not { } text ? current
        : Enum.GetNames<T>().Contains(text, StringComparer.OrdinalIgnoreCase) ? Enum.Parse<T>(text, ignoreCase: true)
        : throw new ArgumentException($"Set {name} to {string.Join(", ", Enum.GetNames<T>())}.");
    private static Parameter Flag(string name, string description, bool required) => new(name, "boolean", description, required);
    private static Parameter Vector(string name, string description, bool required = true, int length = 3) =>
        new(name, "array", description, required, length, "number");
    private static System.Numerics.Vector3? Place(JsonElement a, string name) => a.Vector(name) is { } value ? SceneEditing.Vector(value, name) : null;
    private static Parameter Scene(bool required = true) => Value("scene", "Scene name without .scene.json, or the Assets path of a prefab.", required);
    private static Parameter SceneOnly() => Value("scene", "Scene name without .scene.json. A prefab has no camera to capture.", false);
    private static Parameter NodeId() => Value("nodeId", "Node UUID from scene_inspect.");
    private static Parameter Parent() => Value("parentId", "Parent UUID. Omit for the scene root.", false);
    private static Parameter Additive() => new("additive", "array", "Scene names to load beside the primary scene.", false, ElementType: "string");

    private string[]? SortingNames(JsonElement a, string name, string[]? saved)
    {
        if (a.Strings(name) is not { } names) return saved;
        var layers = (project.Settings.Layers ?? ProjectLayers.Default).Sorting();
        if (Array.Find(names, each => !layers.Contains(each)) is { } unknown) throw new ArgumentException($"There is no sorting layer '{unknown}'. Choose {string.Join(", ", layers.Names)}.");
        return names.Length == 0 ? null : [.. names.Distinct()];
    }

    private static object CameraInfo(Camera camera) => new
    {
        nodeId = camera.Node?.Id, position = SceneEditing.Components(camera.Position), camera.Yaw, camera.Pitch, camera.FieldOfView,
        camera.Near, camera.Far, projection = camera.Projection.ToString(), camera.OrthographicSize, camera.Viewport,
    };

    private static System.Numerics.Vector2 ReadUv(float[] point, string name) =>
        point.Length == 2 ? new System.Numerics.Vector2(point[0], point[1])
        : throw new ArgumentException($"{name} requires two numbers.");

    private static object Summary(SceneFile file) => new
    {
        scene = file.Name, file.Revision, camera = CameraInfo(file.Scene.MainCamera),
        nodes = SceneEditing.Traverse(file.Scene.Root).Select(SceneEditing.Describe).ToArray(),
        environment = EnvironmentInfo(file.Scene),
        rendering = RenderingInfo(file.Scene),
        cameras = file.Scene.Cameras.Settings,
        terrain = TerrainInfo(file.Scene.Landscape),
    };
}

internal static class JsonArguments
{
    public static string Text(this JsonElement a, string key) =>
        a.TextOrNull(key) ?? throw new ArgumentException($"Expected a string for '{key}'.");
    public static string? TextOrNull(this JsonElement a, string key) => a.Value(key)?.GetString();
    public static bool? Flag(this JsonElement a, string key) => a.Value(key)?.GetBoolean();
    public static Guid Id(this JsonElement a, string key) =>
        a.IdOrNull(key) ?? throw new ArgumentException($"Expected a UUID for '{key}'.");
    public static Guid? IdOrNull(this JsonElement a, string key) => a.Value(key) is not { } value ? null
        : value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) ? id : throw new ArgumentException($"Expected a UUID for '{key}'.");
    public static float[]? Vector(this JsonElement a, string key) =>
        a.Value(key)?.EnumerateArray().Select(value => value.GetSingle()).ToArray();
    public static string[]? Strings(this JsonElement a, string key) =>
        a.Value(key)?.EnumerateArray().Select(value => value.GetString() ?? throw new ArgumentException($"{key} requires strings.")).ToArray();
    public static float? Number(this JsonElement a, string key) => a.Value(key)?.GetSingle();
    public static int? Index(this JsonElement a, string key) => a.Value(key) is not { } value ? null
        : value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : throw new ArgumentException($"Expected an integer for '{key}'.");

    private static JsonElement? Value(this JsonElement a, string key) =>
        a.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;
}
