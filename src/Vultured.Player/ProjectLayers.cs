using Vultured.Physics;

namespace Vultured.Player;

internal sealed partial class Workspace
{
    public ProjectSettings UpdateLayers(ProjectLayers layers)
    {
        using var locked = Lock();
        layers.Validate();
        var settings = Settings with { Layers = layers };
        SaveSettings(settings);
        return settings;
    }
}
