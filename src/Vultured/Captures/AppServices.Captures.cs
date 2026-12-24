namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>
    /// Pictures and video clips of the game: <c>App.Captures.TakePicture()</c>, <c>StartClip()</c> and <c>StopClip()</c>, or
    /// <c>KeepLast(30)</c> and <c>SaveLast()</c> after something worth keeping. Events tell the path of each file.
    /// </summary>
    public Captures Captures { get => field ??= new(null); internal init; }

    /// <summary>
    /// The ready-made photo mode: <c>App.PhotoMode.Enable()</c>, or a Photo mode component, gives it to the player, and
    /// <c>App.PhotoMode.Open()</c> opens it.
    /// </summary>
    public PhotoMode PhotoMode { get => field ??= new(null, Captures, Input); internal init; }

    internal Scene LoadedScene => _scene;
}
