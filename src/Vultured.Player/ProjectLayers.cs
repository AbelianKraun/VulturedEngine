using Vultured.Physics;

namespace Vultured.Player;

internal sealed partial class Workspace
{
    public ProjectSettings UpdateLayers(ProjectLayers layers) => UpdateLayers(_ => layers);

    public ProjectSettings UpdateLayers(Func<ProjectLayers, ProjectLayers> change)
    {
        using var locked = Lock();
        var current = Settings;
        var layers = change(current.Layers ?? ProjectLayers.Default);
        layers.Validate();
        var settings = current with { Layers = layers };
        SaveSettings(settings);
        return settings;
    }
}
