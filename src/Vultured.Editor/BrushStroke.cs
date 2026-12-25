namespace Vultured.Editor;

/// <summary>
/// One stroke of a brush that paints the terrain, cuts holes in it or scatters objects on it. It changes the scene touch by
/// touch, and leaves one history step: the scene is read when the stroke starts and when it ends, not at every touch.
/// </summary>
/// <param name="settingsOnly">The stroke adds and removes no objects.</param>
internal sealed class BrushStroke(Scene scene, string name, bool settingsOnly)
{
    private readonly SceneEditState _before = SceneEditState.Capture(scene, settingsOnly: settingsOnly);

    public Scene Owner { get; } = scene;
    public string Name { get; } = name;

    /// <summary>One touch of the ground. It is taken back when it cannot be shown.</summary>
    /// <param name="show">Makes the drawn terrain follow the scene.</param>
    public void Apply(LandscapeSettings next, Action show)
    {
        var before = Owner.Landscape;
        Owner.Landscape = next;
        try { show(); }
        catch
        {
            Owner.Landscape = before;
            show();
            throw;
        }
    }

    /// <summary>Adds the stroke to the history. False when it changed nothing.</summary>
    public bool Record(EditHistory history)
    {
        history.EndGesture();
        return history.Record(Name, _before, SceneEditState.Capture(Owner, settingsOnly: settingsOnly));
    }
}
