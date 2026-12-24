namespace Vultured.Editor;

internal static class PlayableScene
{
    /// <summary>Reads a scene to play it, with the same check as the editor's Play button and export.</summary>
    public static Scene Load(Workspace workspace, ProjectAssets assets, string name)
    {
        var scene = workspace.Load(name).Scene;
        ComponentEditing.ValidateScene(scene, assets);
        return scene;
    }
}
