using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;
using Vultured.Player;

namespace Vultured.Editor;

internal static class BreakableEditing
{
    /// <summary>Cuts the mesh of a node and saves the pieces, beside its model unless <paramref name="key"/> says otherwise.</summary>
    /// <remarks>Another mesh, or an object of another size, gets a file of its own, so that the pieces of the first one stay.</remarks>
    /// <returns>Also whether the pieces are others than those the node had, and than those the file had, so that a number means another piece.</returns>
    /// <exception cref="ArgumentException">The node draws no mesh, or its mesh cannot be cut with these settings.</exception>
    public static (string Key, FractureData Data, bool NewCut, bool FileCut) Fracture(Node node, ProjectAssets assets, FractureSettings settings, string? key)
    {
        if (node.Components?.MeshRenderer?.Mesh is not { } name || new SceneRays(assets).MeshFor(node) is not { } mesh)
            throw new ArgumentException($"'{node.Name}' has no Mesh Renderer with a mesh to cut into pieces.");
        settings = settings.For(node);
        if (key is null)
        {
            var file = node.Components.Breakable?.Fracture is { } own && ProjectAssets.IsFracture(own) && Saved(own)?.Source == name ? own : ProjectAssets.FractureKey(name);
            key = file;
            for (var number = 2; Saved(key) is { } other && (other.Source != name || Differs(other.Settings.Scale ?? Vector3.One)); number++)
                key = $"{file[..^FractureData.Extension.Length]}_{number}{FractureData.Extension}";
        }
        // Read before the file is written over.
        var former = node.Components.Breakable?.Fracture is { } shown && ProjectAssets.IsFracture(shown) ? Saved(shown) : null;
        var written = Saved(key);
        var data = FractureData.Create(mesh, settings, name);
        assets.WriteFracture(key, data, overwrite: true);
        return (key, data, former is null || Recut(former), written is not null && Recut(written));

        bool Recut(FractureData before) => !before.Pieces.Select(static piece => piece.Center).SequenceEqual(data.Pieces.Select(static piece => piece.Center));

        bool Differs(Vector3 size) => Vector3.Distance(size, settings.Scale!.Value) > 0.01f * size.Length();

        FractureData? Saved(string file)
        {
            try { return assets.ReadFracture(file); }
            catch (Exception error) when (error is IOException or InvalidDataException or KeyNotFoundException) { return null; }
        }
    }

    /// <summary>Gives a node its pieces. After a new cut the anchors by number are cleared, because they mean other pieces; anchored sides stay.</summary>
    /// <returns>Also how many anchors were cleared.</returns>
    public static (BreakableSettings Settings, int Cleared) Assign(BreakableSettings? settings, string key, bool newCut)
    {
        settings ??= new();
        return newCut ? (settings with { Fracture = key, Anchors = [] }, settings.Anchors.Length) : (settings with { Fracture = key }, 0);
    }

    /// <summary>The other nodes of a scene with anchors by number in the pieces of a file, which mean others after a new cut.</summary>
    public static Node[] AnchoredIn(Scene scene, string key, Node except) =>
        [.. SceneEditing.Traverse(scene.Root).Where(node => node != except && node.Components?.Breakable is { Anchors.Length: > 0 } settings && settings.Fracture == key)];

    /// <summary>Clears the anchors by number of nodes, and returns how many there were.</summary>
    public static int ClearAnchors(IEnumerable<Node> nodes)
    {
        var cleared = 0;
        foreach (var node in nodes)
        {
            var settings = node.Components!.Breakable!;
            cleared += settings.Anchors.Length;
            node.Components = node.Components with { Breakable = settings with { Anchors = [] } };
        }
        return cleared;
    }

    /// <summary>The nearest piece a ray hits, with each piece moved out by <paramref name="explode"/>.</summary>
    public static int? Pick(FractureData data, Ray ray, float explode)
    {
        int? picked = null;
        var nearest = float.PositiveInfinity;
        for (var piece = 0; piece < data.Pieces.Count; piece++)
        {
            var (hull, moved) = (data.Pieces[piece].Hull, new Ray(ray.Origin - Moved(data, piece, explode), ray.Direction));
            for (var index = 0; index + 2 < hull.Indices.Count; index += 3)
                if (moved.Intersects(Corner(index), Corner(index + 1), Corner(index + 2), true, out var distance, out _, out _) && distance < nearest)
                    (picked, nearest) = (piece, distance);

            Vector3 Corner(int index) => hull.Vertices[(int)hull.Indices[index]].Position;
        }
        return picked;
    }

    /// <summary>How far the exploded view moves a piece: at 1 the pieces are twice as far from the middle.</summary>
    public static Vector3 Moved(FractureData data, int piece, float explode) => (data.Pieces[piece].Center - (data.Min + data.Max) / 2) * explode;

    public static object Describe(string key, FractureData data) => new
    {
        asset = key, source = data.Source, settings = data.Settings, pieces = data.Pieces.Count, chunks = data.Chunks, bonds = data.Bonds.Count, volume = data.Volume, closed = data.IsClosed,
        warning = data.IsClosed ? null : "The mesh has open edges, so some pieces may miss a face. Close it in a modelling program.",
    };
}

internal sealed partial class EditorTools
{
    private Operation[] BreakableTools() =>
    [
        Change("mesh_fracture", "Cut the mesh of a node into Voronoi pieces, save them as a .fracture asset beside its model and give the node a Breakable component with them. A cut that gives other pieces clears the anchors by number, also those of other nodes of the scene that use the same pieces.", (scene, a) =>
        {
            var node = SceneEditing.Find(scene, a.Id("nodeId"));
            var settings = new FractureSettings();
            settings = settings with
            {
                Pieces = a.Index("pieces") ?? settings.Pieces, Seed = a.Index("seed") ?? settings.Seed,
                Chunks = a.Index("chunks") ?? settings.Chunks, InteriorTiling = a.Number("interiorTiling") ?? settings.InteriorTiling,
            };
            var (key, data, newCut, fileCut) = BreakableEditing.Fracture(node, Assets, settings, a.TextOrNull("asset"));
            var (breakable, cleared) = BreakableEditing.Assign(node.Components!.Breakable, key, newCut);
            node.Components = node.Components with { Breakable = breakable };
            if (fileCut) cleared += BreakableEditing.ClearAnchors(BreakableEditing.AnchoredIn(scene, key, node));
            return new { nodeId = node.Id, breakable, anchorsCleared = cleared, fracture = BreakableEditing.Describe(key, data) };
        }, [NodeId(), new Parameter("pieces", "integer", "How many pieces, 2 to 512. Default 24.", false), new Parameter("seed", "integer", "Another number cuts other pieces. Default 1.", false),
            new Parameter("chunks", "integer", "Groups of pieces that break off together; 0 for none.", false),
            new Parameter("interiorTiling", "number", "How often a texture repeats per metre on the faces inside. Default 1.", false),
            Value("asset", $"Path relative to Assets, ending in {FractureData.Extension}. Without it the file goes beside the model.", false)]),
        Sync("fracture_info", "Read a .fracture asset: its settings, and the middle, volume, chunk and neighbours of each piece. The numbers are those of anchors in the Breakable component.", true, a =>
        {
            var data = Assets.ReadFracture(a.Text("asset"));
            var neighbours = data.Bonds.SelectMany(static bond => new[] { (bond.A, bond.B), (bond.B, bond.A) }).ToLookup(static pair => pair.Item1, static pair => pair.Item2);
            return new
            {
                fracture = BreakableEditing.Describe(a.Text("asset"), data), min = data.Min, max = data.Max,
                pieces = data.Pieces.Select((piece, index) => new { index, center = piece.Center, volume = piece.Volume, chunk = piece.Chunk, neighbours = neighbours[index].Order().ToArray() }).ToArray(),
            };
        }, [AssetPath()]),
        Change("debris_budget_set", "Set how many bodies the Breakable objects of a scene may leave behind; beyond it the oldest fade first.", (scene, a) =>
        {
            scene.DebrisBudget = a.Index("budget") is >= 0 and var budget ? budget : throw new ArgumentException("budget is a number from 0.");
            return new { scene.DebrisBudget };
        }, [new Parameter("budget", "integer", "Bodies at once; 200 by default.")]),
    ];
}

internal sealed partial class EditorApp
{
    private static readonly Vector4 AnchorColor = new(1, 0.35f, 0, 1);

    private FractureSettings _fractureSettings = new();
    private string? _fractureShown;
    private bool _showPieces;
    private bool _paintAnchors;
    private float _explode = 0.3f;
    /// <summary>What a drag with the anchor brush sets, and the pieces it has been over.</summary>
    private (bool Anchor, HashSet<int> Done)? _anchorStroke;
    private readonly Dictionary<string, (DateTime Written, FractureData? Data, string? Problem)> _fractures = [];
    private FracturePreview? _fracturePreview;

    /// <summary>The nodes that draw the pieces of the selected object in place of its mesh while it is edited.</summary>
    private sealed class FracturePreview(Node node, FractureData data, object look, Node[] pieces)
    {
        public Node Node => node;
        public Node[] Pieces => pieces;
        public bool Shows(Node other, FractureData fracture, object other2) => node == other && data == fracture && look.Equals(other2);
    }

    private FractureData? ReadFracture(string? key, out string? problem)
    {
        problem = null;
        if (string.IsNullOrEmpty(key) || !ProjectAssets.IsFracture(key)) return null;
        var written = File.GetLastWriteTimeUtc(_assets.TextureFile(key));
        if (!_fractures.TryGetValue(key, out var known) || known.Written != written)
        {
            try { known = (written, _assets.ReadFracture(key), null); }
            catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException) { known = (written, null, error.Message); }
            _fractures[key] = known;
        }
        problem = known.Problem;
        return known.Data;
    }

    private Node? ShownBreakable() => Editing && _showPieces && _selection.Ids.Count == 1 && _selection.Active is { } id
        && SceneEditing.Traverse(_editScene.Root).FirstOrDefault(node => node.Id == id) is { Components.Breakable: not null } node ? node : null;

    /// <summary>Shows the pieces of the selected object apart, once a frame in Edit mode.</summary>
    private void UpdateFracturePreview()
    {
        var node = ShownBreakable();
        var data = node is null ? null : ReadFracture(node.Components!.Breakable!.Fracture, out _);
        if (node is null || data is null)
        {
            HideFracturePreview();
            return;
        }
        var look = (node.Components!.Breakable!.InteriorMaterial, node.Components.MeshRenderer, node.Components.Surface, node.MeshRenderer?.Material);
        if (_fracturePreview?.Shows(node, data, look) != true)
        {
            HideFracturePreview();
            var materials = _graphics.RuntimeResources.ResolveMaterialKey;
            var pieces = data.Pieces.Select((piece, index) =>
            {
                var view = new Node($"Piece {index}") { Transient = true };
                SceneBreakables.Dress(view, view.Add(new Node("Inside") { Transient = true }), node, piece, node.Components.Breakable.InteriorMaterial, materials);
                return node.Add(view);
            }).ToArray();
            _fracturePreview = new(node, data, look, pieces);
            node.Runtime.Breakable!.ShowsPieces = true;
        }
        for (var piece = 0; piece < _fracturePreview!.Pieces.Length; piece++)
            _fracturePreview.Pieces[piece].Transform.Position = BreakableEditing.Moved(data, piece, _explode);
    }

    private void HideFracturePreview()
    {
        if (_fracturePreview is not { } preview) return;
        foreach (var piece in preview.Pieces) preview.Node.Remove(piece);
        if (preview.Node.Runtime.Breakable is { } breakable) breakable.ShowsPieces = false;
        _fracturePreview = null;
    }

    /// <summary>The fields of the Breakable component that need more than the general code. False leaves the field to it.</summary>
    private bool DrawBreakableField(string field, JsonObject settings)
    {
        var value = settings[field] is JsonValue text && text.TryGetValue<string>(out var known) ? known : null;
        switch (field)
        {
            case "fracture":
                if (PickAsset("Pieces", "None", ref value, _assetFiles.Where(ProjectAssets.IsFracture))) settings[field] = value;
                return true;
            case "interiorMaterial":
                string[] choices = ["builtin:Default", "builtin:Ground", .. _assetFiles.Where(ProjectAssets.IsMaterial).Select(file => MaterialAssets.Prefix + file)];
                if (PickAsset("Inside material", "Like the outside", ref value, value is null || choices.Contains(value) ? choices : [value, .. choices])) settings[field] = value;
                return true;
            case "anchorSides":
                var sides = settings[field].Deserialize<AnchorSides>(Workspace.Json);
                var before = sides;
                foreach (var row in new[] { (Label: "Anchored sides", Sides: new[] { AnchorSides.Bottom, AnchorSides.Top }), ("##sides", [AnchorSides.Left, AnchorSides.Right]), ("##ends", [AnchorSides.Front, AnchorSides.Back]) })
                {
                    EditorWidgets.PropertyValue(row.Label);
                    for (var index = 0; index < row.Sides.Length; index++)
                    {
                        var on = sides.HasFlag(row.Sides[index]);
                        if (index > 0) ImGui.SameLine();
                        if (EditorWidgets.Toggle(row.Sides[index].ToString(), ref on)) sides ^= row.Sides[index];
                    }
                }
                if (sides != before) settings[field] = JsonSerializer.SerializeToNode(sides, Workspace.Json);
                return true;
            case "anchors":
                var anchors = settings[field]?.Deserialize<int[]>(Workspace.Json) ?? [];
                EditorWidgets.WrappedText(anchors.Length == 0 ? "No pieces anchored one by one. Paint them with the anchor brush below." : $"{anchors.Length} pieces anchored with the brush.");
                if (anchors.Length > 0 && EditorWidgets.Action("Clear painted anchors")) settings[field] = new JsonArray();
                return true;
            default:
                return false;
        }
    }

    private void DrawBreakableTools(Node node)
    {
        var breakable = node.Components!.Breakable!;
        var data = ReadFracture(breakable.Fracture, out var problem);
        if (problem is not null) EditorWidgets.ErrorText(problem);
        if (data is not null && _fractureShown != breakable.Fracture) _fractureSettings = data.Settings;
        _fractureShown = breakable.Fracture;

        EditorWidgets.Section(EditorIcon.Puzzle, "Fracture");
        var next = (_fractureSettings with { Scale = null }).For(node);
        var pieces = next.Pieces;
        if (EditorWidgets.DragInt("Piece count", ref pieces, 0.3f, 2, 512)) next = next with { Pieces = pieces, Chunks = Math.Min(next.Chunks, pieces) };
        var chunks = next.Chunks;
        if (EditorWidgets.DragInt("Chunks", ref chunks, 0.1f, 0, pieces)) next = next with { Chunks = chunks };
        ImGui.SetItemTooltip("Groups of pieces that break off together. 0 leaves every piece on its own.");
        var seed = next.Seed;
        if (EditorWidgets.DragInt("Seed", ref seed, 0.1f, 0, int.MaxValue)) next = next with { Seed = seed };
        var tiling = next.InteriorTiling;
        if (EditorWidgets.DragFloat("Inside texture per metre", ref tiling, 0.02f, 0.01f, 100)) next = next with { InteriorTiling = tiling };
        _fractureSettings = next;
        if (EditorWidgets.Action(data is null ? "Fracture mesh" : "Fracture again", data is null || next != data.Settings ? EditorTone.Primary : EditorTone.Secondary)) Try(() =>
        {
            string key;
            FractureData made;
            bool newCut, fileCut;
            using (_project.Lock()) (key, made, newCut, fileCut) = BreakableEditing.Fracture(node, _assets, next, null);
            var (assigned, cleared) = BreakableEditing.Assign(breakable, key, newCut);
            Node[] others = fileCut ? BreakableEditing.AnchoredIn(_editScene, key, node) : [];
            Mutate($"Fracture {node.Name}", () =>
            {
                node.Components = node.Components! with { Breakable = assigned };
                cleared += BreakableEditing.ClearAnchors(others);
            }, nodes: [node, .. others]);
            RefreshLists();
            _showPieces = true;
            Report($"{made.Pieces.Count} pieces in {key}{(cleared > 0 ? $". Cleared {cleared} painted anchors, because the pieces are new" : "")}");
        });
        if (data is null) return;
        EditorWidgets.WrappedText($"{data.Pieces.Count} pieces{(data.Chunks > 1 ? $" in {data.Chunks} chunks" : "")}, {data.Bonds.Count} bonds.{(data.IsClosed ? "" : " The mesh has open edges, so some pieces may miss a face.")}");
        EditorWidgets.CheckProperty("Show pieces", ref _showPieces);
        if (!_showPieces) return;
        EditorWidgets.SliderFloat("Exploded view", ref _explode, 0, 2);
        EditorWidgets.CheckProperty("Anchor brush", ref _paintAnchors);
        ImGui.SetItemTooltip("Drag over pieces in the viewport to anchor them; start on an anchored one to let them go.");
    }

    private bool PaintsAnchors(Node? node) => Editing && _paintAnchors && _transformDrag is null && node is not null && _fracturePreview?.Node == node;

    /// <summary>The brush over the pieces, and the outlines of those that are anchored.</summary>
    private bool DrawAnchorBrush(Node node, Vector2 mouse, Vector2 windowSize, bool overView)
    {
        var settings = node.Components!.Breakable!;
        if (ReadFracture(settings.Fracture, out _) is not { } data || !Matrix4x4.Invert(node.WorldMatrix, out var inverse)) return false;
        for (var piece = 0; piece < data.Pieces.Count; piece++)
            if (Breakable.IsAnchored(data, settings, piece)) Outline(piece, settings.Anchors.Contains(piece) ? AnchorColor : AnchorColor with { W = 0.45f });
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _anchorStroke = null;
        if (!overView) return _anchorStroke is not null;
        var ray = _viewCamera.ScreenPointToRay(mouse, windowSize);
        // Keeps its length, so that nearer still means nearer.
        var local = new Ray(Vector3.Transform(ray.Origin, inverse), Vector3.TransformNormal(ray.Direction, inverse));
        if (BreakableEditing.Pick(data, local, _explode) is not { } over) return _anchorStroke is not null;
        Outline(over, Vector4.One);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) _anchorStroke = (!settings.Anchors.Contains(over), []);
        if (_anchorStroke is not { } stroke) return false;
        if (stroke.Done.Add(over) && settings.Anchors.Contains(over) != stroke.Anchor)
            Try(() => MutateNode($"Anchor pieces of {node.Name}", node, () => node.Runtime.Breakable!.Settings = settings with
            {
                Anchors = [.. (stroke.Anchor ? settings.Anchors.Append(over) : settings.Anchors.Where(piece => piece != over)).Order()],
            }, mergeUndo: stroke.Done.Count > 1));
        return true;

        void Outline(int piece, Vector4 color)
        {
            var (hull, moved) = (data.Pieces[piece].Hull, Matrix4x4.CreateTranslation(BreakableEditing.Moved(data, piece, _explode)) * node.WorldMatrix);
            var normals = new Dictionary<(uint From, uint To), Vector3>();
            for (var index = 0; index + 2 < hull.Indices.Count; index += 3)
            {
                var (a, b, c) = (hull.Indices[index], hull.Indices[index + 1], hull.Indices[index + 2]);
                normals[(a, b)] = normals[(b, c)] = normals[(c, a)] = Vector3.Normalize(Vector3.Cross(Corner(b) - Corner(a), Corner(c) - Corner(a)));
            }
            // Every edge belongs to two triangles, one each way. Those across a flat face are left out.
            foreach (var ((from, to), normal) in normals)
                if (from < to && !(normals.TryGetValue((to, from), out var other) && Vector3.Dot(normal, other) > 0.999f)) DebugDraw.OverlayLine(Corner(from), Corner(to), color);

            Vector3 Corner(uint vertex) => Vector3.Transform(hull.Vertices[(int)vertex].Position, moved);
        }
    }
}
