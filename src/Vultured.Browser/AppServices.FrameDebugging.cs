namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>Asks the web renderer for the frame that the scripts are about to finish.</summary>
    internal Action<Action<FrameReport>>? FrameRequests { get; init; }

    private void RequestFrame(Action<FrameReport> taken) =>
        (FrameRequests ?? throw new PlatformNotSupportedException("This player does not capture frames."))(taken);
}
