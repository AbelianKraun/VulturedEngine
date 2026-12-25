using System.Numerics;

namespace Vultured;

/// <summary>The window as the game of a replay sees it: as large as it was in the recording. What the game asks of it stays with the game.</summary>
internal sealed class SessionWindow(PlaySession session, IWindowBackend window) : IWindowBackend
{
    private Vector2? _size;

    public WindowRequest Request { get; set; } = window.Request with { Resolution = new(session.Tape!.Width, session.Tape.Height) };
    public WindowMode Mode => Request.Mode;
    public Vector2 Size => session.Tape is SessionReader tape ? (_size = new(tape.Width, tape.Height)).Value : _size is { } last ? last : window.Size;
    public Display Display => window.Display;
    public IReadOnlyList<Display> Displays => window.Displays;
    public Ui.Thickness SafeArea => window.SafeArea;
    public bool IsHandheld => window.IsHandheld;
    public void Quit() => window.Quit();
}
