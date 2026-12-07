using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>
/// The inspector card of one component on one node, edited live: each field change is validated and written at once.
/// The card keeps no copy of the settings and reads the node every frame, so undo, redo, CLI and script edits show at once.
/// </summary>
internal sealed class ComponentCard(Guid node, ComponentType type)
{
    /// <summary>A value the validator refused. Its field shows it in red until the user changes it or the component changes.</summary>
    internal sealed record Rejection(string Field, JsonNode? Value, string Message, string Basis);

    private string? _gesture;

    public Guid Node { get; } = node;
    public ComponentType Type { get; } = type;
    public Rejection? Rejected { get; private set; }

    /// <summary>The settings the card shows: the node's component, with a refused value over its field while nothing else changed.</summary>
    public JsonObject? Read(Node node)
    {
        if (Type.Get(node) is not { } settings) return null;
        var current = Type.Serialize(settings);
        if (Rejected is { } rejected)
        {
            if (rejected.Basis == current.ToJsonString()) current[rejected.Field] = rejected.Value?.DeepClone();
            else Rejected = null;
        }
        return current;
    }

    /// <summary>
    /// Writes <paramref name="field"/> as one undo step, merged into the previous step while the same field is still being
    /// dragged or typed. A value the validator refuses is not written and becomes <see cref="Rejected"/>.
    /// </summary>
    public bool Edit(Node node, string field, JsonNode? value, ProjectAssets assets, EditHistory history)
    {
        var basis = Type.Get(node) is { } current ? Type.Serialize(current).ToJsonString() : "";
        object settings;
        try
        {
            settings = Type.Validated(node, new JsonObject { [field] = value?.DeepClone() }, assets);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Rejected = new(field, value?.DeepClone(), error.GetBaseException().Message, basis);
            return false;
        }

        Rejected = null;
        var name = $"Change {Type.Label} {ComponentEditing.FieldLabel(field).ToLowerInvariant()} of {node.Name}";
        var before = SceneEditState.Capture([node]);
        Type.Assign(node, settings);
        if (_gesture != field) history.EndGesture();
        history.Record(name, before, SceneEditState.Capture([node]), mergeKey: name);
        _gesture = field;
        return true;
    }

    /// <summary>Ends the drag or typing in progress, so the next change starts a new undo step.</summary>
    public void EndGesture() => _gesture = null;
}
