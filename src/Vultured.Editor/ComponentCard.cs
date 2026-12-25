using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>
/// The inspector card of one component on the selected nodes, edited live: each field change is validated and written at once.
/// The card shows the first node, the active one, and looks every frame which settings it holds, so undo, redo, CLI and script
/// edits show at once.
/// </summary>
internal sealed class ComponentCard(IReadOnlyList<Guid> nodes, ComponentType type)
{
    /// <summary>A value the validator refused. Its field shows it in red until the user changes it or the component changes.</summary>
    internal sealed record Rejection(string Field, JsonNode? Value, string Message, string Basis);

    private string? _gesture;
    private object?[] _compared = [];
    private object? _read;
    private JsonObject _shown = [];
    private IReadOnlySet<string> _mixed = new HashSet<string>();

    public IReadOnlyList<Guid> Nodes { get; } = nodes;
    public ComponentType Type { get; } = type;
    public Rejection? Rejected { get; private set; }

    /// <summary>The settings as the last <see cref="Read"/> gave them, before any widget wrote into them. Not to be changed.</summary>
    public JsonObject Unedited { get; private set; } = [];

    /// <summary>
    /// The settings the card shows: the first node's component, with a refused value over its field while nothing else changed.
    /// The widgets write into them. They stay the same object until the node holds other settings or something was written.
    /// </summary>
    public JsonObject? Read(IReadOnlyList<Node> nodes)
    {
        if (Type.Get(nodes[0]) is not { } settings) return null;
        if (Rejected is { } rejected)
        {
            _read = null;
            Unedited = Type.Shown(settings);
            if (rejected.Basis == Basis(nodes)) Unedited[rejected.Field] = rejected.Value?.DeepClone();
            else Rejected = null;
            return _shown = Unedited.DeepClone().AsObject();
        }
        if (!ReferenceEquals(settings, _read)) (_read, Unedited) = (settings, Type.Shown(settings));
        else if (JsonNode.DeepEquals(_shown, Unedited)) return _shown;
        return _shown = Unedited.DeepClone().AsObject();
    }

    /// <summary>
    /// The fields whose value differs between the nodes, such as <c>intensity</c>, with the members that differ, such as
    /// <c>size.x</c>. The settings are immutable records, so nothing is compared again until a node holds another one.
    /// </summary>
    public IReadOnlySet<string> Mixed(IReadOnlyList<Node> nodes)
    {
        if (_compared.Length == nodes.Count && !nodes.Where((node, index) => !ReferenceEquals(Type.Get(node), _compared[index])).Any()) return _mixed;
        _compared = [.. nodes.Select(Type.Get)];
        return _mixed = MixedValues.Of([.. _compared.Distinct().Select(settings => settings is null ? [] : Type.Comparable(settings))]);
    }

    /// <summary>
    /// Writes <paramref name="field"/> on every node as one undo step, merged into the previous step while the same field is
    /// still being dragged or typed. Of a vector, only the members that differ from the first node's are written, unless
    /// <paramref name="whole"/>. A value the validator refuses on any node is written to none and becomes <see cref="Rejected"/>.
    /// </summary>
    public bool Edit(IReadOnlyList<Node> nodes, string field, JsonNode? value, ProjectAssets assets, EditHistory? history, bool whole = false)
    {
        var shown = Type.Get(nodes[0]) is { } active ? Type.Comparable(active)[field] : null;
        var perMember = !whole && nodes.Count > 1 && Array.Find(Type.Fields, candidate => candidate.Name == field) is { PerMember: true };
        var settings = new object[nodes.Count];
        for (var index = 0; index < settings.Length; index++)
        {
            var node = nodes[index];
            try
            {
                var own = perMember && Type.Get(node) is { } mine ? Type.Comparable(mine)[field] : null;
                var written = index > 0 && field == "layers" && Type.Get(nodes[0]) is TilemapSettings first && Type.Get(node) is TilemapSettings map
                    ? TilemapEditing.LayersFor(map, first, value) : MixedValues.Patch(own, shown, value);
                var patch = new JsonObject { [field] = written };
                // The start clip is a name, so it goes with the clip that has it.
                if (field == "clips" && Type.Get(node) is SpriteAnimatorSettings animator && Type.Get(nodes[0]) is SpriteAnimatorSettings shownAnimator)
                    patch["clip"] = SpriteClipEditing.Start(animator, shownAnimator.Clips, value.Deserialize<SpriteClip[]>(Workspace.Json) ?? [],
                        () => node.Components?.Sprite?.Texture is { Length: > 0 } image ? assets.ReadSprites(image)?.Clips : null);
                settings[index] = Type.Validated(node, patch, assets);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                var message = error.GetBaseException().Message;
                Rejected = new(field, value?.DeepClone(), nodes.Count > 1 ? $"{node.Name}: {message}" : message, Basis(nodes));
                return false;
            }
        }

        Rejected = null;
        var name = $"Change {Type.Label} {ComponentEditing.FieldInSentence(Type, field)} of {MixedValues.Subject(nodes)}";
        var before = history is null ? null : SceneEditState.Capture(nodes);
        for (var index = 0; index < settings.Length; index++) Type.Assign(nodes[index], settings[index]);
        if (_gesture != field) history?.EndGesture();
        history?.Record(name, before!, SceneEditState.Capture(nodes), mergeKey: name);
        _gesture = field;
        return true;
    }

    /// <summary>
    /// Ends the typing in <paramref name="field"/> because the user gave it up, and forgets a refused value. True when it had
    /// written to the nodes, which <see cref="EditHistory.CancelGesture"/> takes back.
    /// </summary>
    public bool Cancel(string field)
    {
        var written = _gesture == field;
        (_gesture, Rejected) = (null, null);
        return written;
    }

    /// <summary>Ends the drag or typing in progress, so the next change starts a new undo step.</summary>
    public void EndGesture() => _gesture = null;

    private string Basis(IReadOnlyList<Node> nodes) =>
        string.Join('\n', nodes.Select(node => Type.Get(node) is { } settings ? Type.Serialize(settings).ToJsonString() : ""));
}
