namespace Vultured.Editor;

/// <summary>
/// Whether Play's App view fills the editor window, over the panels. Only a running Play enters it, and it ends with
/// Play: the editor calls <see cref="Sync"/> every frame, so Stop, or a Play that fails, always brings the layout back.
/// </summary>
internal sealed class GameFullscreen
{
    public bool Active { get; private set; }

    /// <summary>Enters fullscreen while <paramref name="playing"/>, or leaves it.</summary>
    public void Toggle(bool playing) => Active = playing && !Active;

    public void Sync(bool playing)
    {
        if (!playing) Active = false;
    }
}
