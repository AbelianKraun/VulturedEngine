using Silk.NET.Input;
using Vultured;

/// <summary>
/// Steps the whole scene through the debug views: U shows the next one and Y the one before. X opens a corner view of the
/// same camera that keeps the lit picture, since a <see cref="View"/> can choose its own.
/// </summary>
internal sealed class DebugViewDemo : KeyScript
{
    private static readonly DebugView[] All = Enum.GetValues<DebugView>();
    private View[]? _views;

    public DebugView Current => Scene.Rendering.DebugView;

    public override void Update(Time time)
    {
        if (Pressed(Key.U)) Show(1);
        if (Pressed(Key.Y)) Show(-1);
        if (Pressed(Key.X)) ToggleCorner();
    }

    private void Show(int step)
    {
        Scene.Rendering.DebugView = All[((int)Current + step + All.Length) % All.Length];
        Log.Info($"Debug view demo: {Current}.");
    }

    private void ToggleCorner()
    {
        if (_views is not null)
        {
            RemoveCorner();
            return;
        }
        _views =
        [
            new View(Scene.MainCamera),
            new View(Scene.MainCamera) { Viewport = new(0.68f, 0.03f, 0.3f, 0.3f), Order = 1, DebugView = DebugView.Lit },
        ];
        foreach (var view in _views) Scene.Views.Add(view);
    }

    private void RemoveCorner()
    {
        foreach (var view in _views ?? []) Scene.Views.Remove(view);
        _views = null;
    }

    public override void Stop()
    {
        RemoveCorner();
        Scene.Rendering.DebugView = DebugView.Lit;
    }
}
