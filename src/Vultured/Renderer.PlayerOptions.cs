namespace Vultured;

public sealed unsafe partial class Renderer
{
    /// <summary>What the player chose about the picture. The application replaces it with the session's.</summary>
    internal PlayerOptions Options
    {
        get;
        set => PostVolumes.Options = field = value;
    } = new();
}
