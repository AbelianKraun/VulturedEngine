using System.Text.Json.Serialization;

namespace Vultured.Player;

internal sealed record ProjectWindow(int Width = 1440, int Height = 880, int Samples = 4, bool VSync = true)
{
    /// <summary>How the desktop player starts. The browser always starts in the page.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public WindowMode Mode { get; init; }
    /// <summary>Frames per second, or 0 for no limit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int FrameRateCap { get; init; }
    /// <summary>The smallest size the player can give the window, or 0 for none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int MinimumWidth { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int MinimumHeight { get; init; }

    /// <summary>What the player asks of its window on top of <paramref name="opened"/>, the window as it opened.</summary>
    public WindowRequest Over(WindowRequest opened) => opened with
    {
        Mode = Mode, FrameRateCap = FrameRateCap,
        MinimumSize = MinimumWidth > 0 || MinimumHeight > 0 ? new(MinimumWidth, MinimumHeight) : default,
    };
}
