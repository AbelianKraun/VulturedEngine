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
    public void ShiftTakesTheImagesBetweenTwoOfThoseShown()
    {
        AssetEntry[] shown = [new(AssetEntryKind.Folder, "Enemies"), new(AssetEntryKind.Asset, "Walk/a.png"), new(AssetEntryKind.Asset, "robot.gltf"),
            new(AssetEntryKind.Asset, "Run/b.png"), new(AssetEntryKind.Asset, "c.png"), new(AssetEntryKind.Script, "Walk.cs")];
        Assert.Equal(["Walk/a.png", "Run/b.png", "c.png"], AssetBrowserView.ImagesBetween(shown, "c.png", "Walk/a.png"));
        Assert.Empty(AssetBrowserView.ImagesBetween(shown, "hidden.png", "c.png"));
        Assert.Empty(AssetBrowserView.ImagesBetween(shown, null, "c.png"));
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
    public void ShortDocksFitTheCaptionWithoutChangingThePreferredZoom()
    {
        var view = new AssetBrowserView(AssetBrowserView.DefaultZoom, "R", AssetType.Code, AssetScope.Project);
        Assert.Equal(64, view.ForHeight(86).TileSize);
        Assert.True((view with { Zoom = 1 }).ForHeight(86).TileSize < view.ForHeight(86).TileSize);
        Assert.Equal(view, view.ForHeight(120));
        Assert.True(view.ForHeight(86).Shows("Scripts/Rotate.cs", "Elsewhere"));
        Assert.Equal(AssetBrowserView.DefaultZoom, view.Zoom);
        Assert.Equal(3, (view with { Zoom = 3 }).ForHeight(86).Zoom);
    }

    [Theory]
    [InlineData(180, false, false, false, false)]
    [InlineData(340, false, false, false, false)]
    [InlineData(580, true, true, false, false)]
    [InlineData(920, true, true, true, false)]
    [InlineData(1420, true, true, true, true)]
    public void NarrowBrowserPrioritizesSearchOverTheTreeAndInlineControls(float width,
        bool tree, bool zoom, bool filters, bool scopeLabels)
    {
        var layout = new AssetBrowserLayout(width);
        Assert.Equal(tree, layout.TreeWidth(220) > 0);
        Assert.True(layout.TreeWidth(600) <= width * .42f);
        Assert.Equal(zoom, layout.InlineZoom);
        Assert.Equal(filters, layout.InlineFilters);
        Assert.Equal(scopeLabels, layout.ScopeLabels);
    }

    [Fact]
    public void GridShowsTheAuthoredNameAndFilteredListKeepsTheWholePath()
    {
        var view = new AssetBrowserView(2, "bos", AssetType.All, AssetScope.Project);
        Assert.Equal("boss", view.LabelFor("Enemies/boss.material.json"));
        Assert.Equal("boss.2", view.LabelFor("Enemies/boss.2.prefab.json"));
        Assert.Equal("boss.cs", view.LabelFor("Enemies/boss.cs"));
        Assert.Equal("Assets/Enemies/boss.material.json", (view with { Zoom = 0 }).LabelFor("Enemies/boss.material.json"));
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
