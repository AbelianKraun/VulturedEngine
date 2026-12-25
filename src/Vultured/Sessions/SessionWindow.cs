using System.Numerics;

namespace Vultured;

/// <summary>
/// The window as the game of a replay sees it: as large as it was in the recording. What the game asks of it stays with the
/// game until the replay ends, and from there on it is the player's window.
/// </summary>
internal sealed class SessionWindow(PlaySession session, IWindowBackend window) : IWindowBackend
{
    private WindowRequest _request = window.Request with { Resolution = new(session.Tape!.Width, session.Tape.Height) };

    private bool Replays => session.Tape is SessionReader;

    public WindowRequest Request
    {
        get => Replays ? _request : window.Request;
        set
        {
            if (Replays) _request = value;
            else window.Request = value;
        }
    }

    public WindowMode Mode => Replays ? _request.Mode : window.Mode;
    public Vector2 Size => session.Tape is SessionReader tape ? new(tape.Width, tape.Height) : window.Size;
    public Display Display => window.Display;
    public IReadOnlyList<Display> Displays => window.Displays;
    public Ui.Thickness SafeArea => window.SafeArea;
    public bool IsHandheld => window.IsHandheld;
    public void Quit() => window.Quit();
}
