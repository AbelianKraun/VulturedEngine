using System.Numerics;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>
/// Changes the nodes and settings of a running scene: the edit reaches what the scene runs with at once, and
/// <see cref="PlayChanges"/> learns what the user changed. The difference is taken around the edit alone, so what the game
/// does between two edits is never the user's.
/// </summary>
internal sealed class LiveEditing(PlayChanges changes, IReadOnlyDictionary<string, ScriptField[]> fields)
{
    /// <summary>What the nodes shown with their live script fields really store.</summary>
    private readonly Dictionary<Node, Dictionary<string, JsonObject>?> _stored = [];

    public PlayChanges Changes => changes;

    /// <summary>
    /// Until it is disposed, the script fields the nodes store are the ones their running scripts hold, so everything that
    /// reads or edits stored fields shows and changes the live ones.
    /// </summary>
    public IDisposable ShowFields(SceneRuntime runtime, IReadOnlyList<Node> nodes)
    {
        var shown = nodes.Where(node => !_stored.ContainsKey(node)).ToArray();
        foreach (var node in shown)
        {
            _stored.Add(node, node.BehaviourFields);
            node.BehaviourFields = LiveFields(runtime, node);
        }
        return new Showing(this, shown);
    }

    private sealed class Showing(LiveEditing owner, Node[] nodes) : IDisposable
    {
        public void Dispose()
        {
            foreach (var node in nodes)
                if (owner._stored.Remove(node, out var stored)) node.BehaviourFields = stored;
        }
    }

    private Dictionary<string, JsonObject>? LiveFields(SceneRuntime runtime, Node node)
    {
        var shown = Copy(node.BehaviourFields) ?? new(StringComparer.Ordinal);
        foreach (var script in runtime.ScriptsOn(node))
        {
            var type = script.GetType().FullName!;
            if (!node.Behaviours.Contains(type) || !fields.TryGetValue(type, out var known)) continue;
            var values = BehaviourFields.Capture(script, report: false);
            var held = shown.GetValueOrDefault(type) ?? [];
            foreach (var field in known)
            {
                if (!values.TryGetPropertyValue(field.Name, out var value)) continue;
                value ??= field.Kind switch
                {
                    ScriptFieldKind.Text => "",
                    ScriptFieldKind.Asset => ScriptValue.Write(field.Kind, ""),
                    _ => null,
                };
                // Nothing is stored for a value the script starts with.
                if (value is null || value.ToJsonString() == (field.Default?.ToJsonString() ?? (field.Kind == ScriptFieldKind.Asset ? ScriptValue.Write(field.Kind, "").ToJsonString() : null)))
                    held.Remove(field.Name);
                else held[field.Name] = value.DeepClone();
            }
            if (held.Count > 0) shown[type] = held;
            else shown.Remove(type);
        }
        return shown.Count > 0 ? shown : null;
    }

    /// <summary>
    /// Runs an edit of <paramref name="nodes"/> and hands what it changed to the running scene. An edit that fails leaves the
    /// nodes as they were.
    /// </summary>
    /// <param name="graphics">Null without a window.</param>
    public void Change(string scene, SceneRuntime runtime, SceneGraphics? graphics, IReadOnlyList<Node> nodes, Action edit)
    {
        using var _ = ShowFields(runtime, nodes);
        var before = nodes.Select(node => new State(node)).ToArray();
        var saved = nodes.Select(Save).ToArray();
        try
        {
            edit();
            foreach (var state in before) state.CheckStructure();
            for (var index = 0; index < nodes.Count; index++) Refresh(runtime, graphics, nodes[index], before[index]);
        }
        catch
        {
            foreach (var state in before)
            {
                var failed = state.Node.Components;
                state.Restore();
                if (!ReferenceEquals(failed, state.Components)) runtime.Refresh(state.Node, failed, moved: false);
                graphics?.Refresh(state.Node, failed);
            }
            throw;
        }
        for (var index = 0; index < nodes.Count; index++) Record(scene, runtime, nodes[index], saved[index]);
    }

    /// <summary>Hands the place of nodes that a drag moves to the running scene. <see cref="RecordDrag"/> follows when it ends.</summary>
    public static void Follow(SceneRuntime runtime, IEnumerable<Node> nodes)
    {
        foreach (var node in nodes) runtime.Refresh(node, node.Components, moved: true);
    }

    /// <summary>
    /// Records a drag that began with <paramref name="before"/> and left the node as <paramref name="after"/>. The game ran
    /// meanwhile, so only what a gizmo changes counts: the place of a node, its sprite, and with <paramref name="pivot"/> the
    /// outlines that <see cref="SpriteGesture.SetPivot"/> moves along.
    /// </summary>
    public void RecordDrag(string scene, Node node, JsonObject before, JsonObject after, bool pivot = false) => changes.Record(scene, node,
        [.. PlayChanges.Differences(before, after).Where(change => change.Path.Split('/')[0] is "position" or "rotation" or "scale"
            || change.Path.StartsWith("components/sprite/", StringComparison.Ordinal)
            || pivot && change.Path is "components/rigidBody2D/colliders" or "components/light2D/points" or "components/shadowCaster2D/points")]);

    private void Record(string scene, SceneRuntime runtime, Node node, JsonObject before)
    {
        var values = PlayChanges.Differences(before, Save(node));
        foreach (var (path, value) in values)
            if (path.Split('/') is ["behaviourFields", var type, var field]) WriteField(runtime, node, type, field, value);
        // A spawned object is saved with what its nodes store and not with every value its scripts hold.
        var shown = node.BehaviourFields;
        node.BehaviourFields = _stored[node];
        try { changes.Record(scene, node, values); }
        finally { node.BehaviourFields = shown; }
    }

    private void WriteField(SceneRuntime runtime, Node node, string type, string field, JsonNode? value)
    {
        var known = fields.GetValueOrDefault(type) is { } described ? Array.Find(described, each => each.Name == field) : null;
        foreach (var script in runtime.ScriptsOn(node))
            if (known is not null && script.GetType().FullName == type)
                BehaviourFields.Restore(script, new JsonObject { [field] = (value ?? known.Default)?.DeepClone() });
        // Objects the game copies from this one start with the value too.
        var shown = node.BehaviourFields;
        node.BehaviourFields = _stored[node];
        if (value is null) node.ClearBehaviourField(type, field);
        else node.StoreBehaviourField(type, field, value.DeepClone());
        _stored[node] = node.BehaviourFields;
        node.BehaviourFields = shown;
    }

    /// <summary>Runs an edit of a running scene's settings. Its systems read them as they run. An edit that fails leaves them as they were.</summary>
    /// <param name="graphics">Null without a window.</param>
    public void ChangeSettings(string name, Scene scene, SceneGraphics? graphics, Action edit)
    {
        var before = PlayChanges.Settings(scene);
        var skybox = scene.Rendering.SkyboxKey;
        try { edit(); }
        catch
        {
            Restore(scene, before);
            throw;
        }
        if (scene.Rendering.SkyboxKey != skybox) graphics?.BindSkybox(scene);
        changes.Record(name, PlayChanges.SettingDifferences(before, PlayChanges.Settings(scene)));
    }

    /// <summary>Puts back the settings that differ from <paramref name="before"/>, and leaves the others to the systems that run with them.</summary>
    private static void Restore(Scene scene, JsonObject before)
    {
        var changed = PlayChanges.SettingDifferences(before, PlayChanges.Settings(scene)).Select(change => change.Path.Split('/')[0]).Distinct().ToArray();
        if (changed.Length == 0) return;
        before["root"] = Save(new Node("Root"));
        var saved = Workspace.Decode(before.ToJsonString());
        foreach (var name in changed)
        {
            if (typeof(Scene).GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase) is not { } setting) continue;
            var (from, to) = (setting.GetValue(saved), setting.GetValue(scene));
            // The wind, the cameras and the like keep running and take their settings.
            if (setting.PropertyType.GetProperty("Settings") is { CanWrite: true } settings) settings.SetValue(to, settings.GetValue(from));
            else setting.SetValue(scene, from);
        }
    }

    public static JsonObject Save(Node node) => JsonNode.Parse(SceneSerializer.SaveNodeFields(node))!.AsObject();

    private static void Refresh(SceneRuntime runtime, SceneGraphics? graphics, Node node, State before)
    {
        graphics?.Refresh(node, before.Components);
        runtime.Refresh(node, before.Components, before.Moved);
    }

    private static Dictionary<string, JsonObject>? Copy(Dictionary<string, JsonObject>? stored) =>
        stored?.ToDictionary(pair => pair.Key, pair => pair.Value.DeepClone().AsObject(), StringComparer.Ordinal);

    /// <summary>What an edit can change on a node.</summary>
    private sealed class State(Node node)
    {
        private readonly (string Name, bool Visible, uint LayerMask, string? Tag) _labels = (node.Name, node.Visible, node.LayerMask, node.Tag);
        private readonly (Vector3 Position, Quaternion Rotation, Vector3 Scale) _place = Place(node);
        private readonly Dictionary<string, JsonObject>? _fields = Copy(node.BehaviourFields);
        private readonly string[] _behaviours = [.. node.Behaviours];
        private readonly PrefabLink? _prefab = node.Prefab;

        public Node Node => node;
        public NodeComponents? Components { get; } = node.Components;
        public bool Moved => Place(node) != _place;

        private static (Vector3, Quaternion, Vector3) Place(Node node) => (node.Transform.Position, node.Transform.Rotation, node.Transform.Scale);

        public void CheckStructure()
        {
            if (!node.Behaviours.SequenceEqual(_behaviours)) throw new InvalidOperationException("Stop Play to attach or remove a behaviour.");
            if (!ReferenceEquals(node.Prefab, _prefab)) throw new InvalidOperationException("Stop Play to unpack a prefab.");
        }

        public void Restore()
        {
            (node.Name, node.Visible, node.LayerMask, node.Tag) = _labels;
            (node.Transform.Position, node.Transform.Rotation, node.Transform.Scale) = _place;
            node.BehaviourFields = _fields;
            node.Behaviours.Clear();
            node.Behaviours.AddRange(_behaviours);
            node.Components = Components;
            node.Prefab = _prefab;
        }
    }
}
