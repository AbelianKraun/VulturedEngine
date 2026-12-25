namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    public static bool IsInputMap(string key) => key.EndsWith(InputActionMap.Extension, StringComparison.OrdinalIgnoreCase);

    public InputActionMap ReadInputMap(string key)
    {
        if (!IsInputMap(key)) throw new ArgumentException($"Expected an Assets path ending in {InputActionMap.Extension}.");
        using var reader = new StreamReader(Open(key));
        return InputActionMap.Parse(reader.ReadToEnd());
    }

    public void WriteInputMap(string key, InputActionMap map, bool overwrite)
    {
        if (!IsInputMap(key)) throw new ArgumentException($"Expected an Assets path ending in {InputActionMap.Extension}.");
        map.Validate();
        Workspace.Write(TextureFile(key), map.ToJson(), overwrite);
        _ = Metadata(key);
    }
}

internal sealed partial class Workspace
{
    /// <summary>The actions the project's game starts with, or null when its settings name none.</summary>
    public InputActionMap? ReadInputMap(ProjectSettings settings) =>
        settings.InputMap is { } key ? new ProjectAssets(Assets).ReadInputMap(key) : null;

    public ProjectSettings SetInputMap(string? key)
    {
        using var locked = Lock();
        var settings = WithInputMap(Settings, key);
        SaveSettings(settings);
        return settings;
    }

    private ProjectSettings WithInputMap(ProjectSettings current, string? key)
    {
        if (key is not null) _ = new ProjectAssets(Assets).ReadInputMap(key);
        return current with { InputMap = key };
    }
}
