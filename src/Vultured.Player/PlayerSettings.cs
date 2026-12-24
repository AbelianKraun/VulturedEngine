using Silk.NET.Input;

namespace Vultured.Player;

internal sealed record PlayerSettings(string Name, string Scene, string[] Scenes, string Version,
    ProjectWindow? Window = null, string? Icon = null, string Configuration = "Release",
    ProjectLayers? Layers = null, string[]? Additive = null, string? Splash = null,
    Dictionary<string, Key>? Input = null, string? Company = null,
    InputActionMap? InputActions = null, AudioMixerSettings? Audio = null, PlayerOptionSettings? Options = null,
    IReadOnlyList<QualityTier>? QualityTiers = null);

internal static class PlayerPackage
{
    public const string Manifest = "player.json";
    public const string Pack = "game.pack";
    public const string Scripts = "Vultured.Scripts.dll";
    public static string BakeEntry(string key) => "bakes/" + key;
    public static string SceneEntry(string name) => "scenes/" + name + ".bin";
    /// <summary>A prefab scripts can spawn, stored as a scene whose root has the prefab as its one child.</summary>
    public static string PrefabEntry(string key) => "prefabs/" + key + ".bin";
    public static string MissingPrefab(string key) =>
        $"The prefab '{key}' is not in the game package. Name it in a script string literal or a script field, or list it in build.extraAssets.";
}
