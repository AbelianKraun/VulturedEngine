using Vultured.Editor;

namespace Vultured.Tests;

public sealed class AssetBrowserViewTests
{
    private static readonly string[] Files =
    [
        "checker.png", "robot.gltf", "beep.wav", "Scripts/Rotate.cs",
        "Enemies/Zombie/zombie.png", "Enemies/Zombie/Zombie.cs", "Enemies/boss.material.json",
    ];

    private static string[] Shown(AssetBrowserView view, string folder) => Files.Where(file => view.Shows(file, folder)).ToArray();

    [Fact]
    public void WithoutFiltersShowsOnlyTheOpenFolder()
    {
        var view = new AssetBrowserView(AssetBrowserView.DefaultZoom, "", AssetType.All, AssetScope.Project);
        Assert.Equal(["checker.png", "robot.gltf", "beep.wav"], Shown(view, ""));
        Assert.Equal(["Enemies/boss.material.json"], Shown(view, "Enemies"));
    }

    [Fact]
    public void FolderScopeSearchesTheOpenFolderAndItsSubfolders()
    {
        var view = new AssetBrowserView(AssetBrowserView.DefaultZoom, "zombie", AssetType.All, AssetScope.Folder);
        Assert.Equal(["Enemies/Zombie/zombie.png", "Enemies/Zombie/Zombie.cs"], Shown(view, "Enemies"));
        Assert.Empty(Shown(view, "Scripts"));
    }

    [Fact]
    public void ProjectScopeSearchesEveryFolder()
    {
        var view = new AssetBrowserView(AssetBrowserView.DefaultZoom, "", AssetType.Code, AssetScope.Project);
        Assert.Equal(["Scripts/Rotate.cs", "Enemies/Zombie/Zombie.cs"], Shown(view, "Scripts"));
    }

    [Fact]
    public void TypeAndKeywordCombine()
    {
        var view = new AssetBrowserView(AssetBrowserView.DefaultZoom, "ZOM", AssetType.Textures, AssetScope.Project);
        Assert.Equal(["Enemies/Zombie/zombie.png"], Shown(view, ""));
        Assert.Equal(AssetType.Materials, AssetBrowserView.TypeOf("Enemies/boss.material.json"));
        Assert.Equal(AssetType.Audio, AssetBrowserView.TypeOf("beep.wav"));
        Assert.Equal(AssetType.Models, AssetBrowserView.TypeOf("robot.gltf"));
    }

    [Fact]
    public void ZoomingOutPastTheSmallestTileShowsTheList()
    {
        Assert.False(new AssetBrowserView(AssetBrowserView.DefaultZoom, "", AssetType.All, AssetScope.Folder).IsList);
        Assert.True(new AssetBrowserView(AssetBrowserView.ClampZoom(-3), "", AssetType.All, AssetScope.Folder).IsList);
        Assert.Equal(AssetBrowserView.MaxZoom, AssetBrowserView.ClampZoom(99));
        Assert.True(new AssetBrowserView(1, "", AssetType.All, AssetScope.Folder).TileSize
            < new AssetBrowserView(AssetBrowserView.MaxZoom, "", AssetType.All, AssetScope.Folder).TileSize);
    }
}
