using Silk.NET.Input;

namespace Vultured.Player;

internal sealed record PlayerSettings(string Name, string Scene, string[] Scenes, string Version,
    ProjectWindow? Window = null, string? Icon = null, string Configuration = "Release",
    ProjectLayers? Layers = null, string[]? Additive = null, string? Splash = null,
    Dictionary<string, Key>? Input = null);

internal static class PlayerPackage
{
    public const string Manifest = "player.json";
    public const string Pack = "game.pack";
    public const string Scripts = "Vultured.Scripts.dll";
    public static string BakeEntry(string key) => "bakes/" + key;
    public static string SceneEntry(string name) => "scenes/" + name + ".bin";
}
