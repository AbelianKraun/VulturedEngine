using System.Numerics;
using Vultured.Editor;

namespace Vultured.Tests;

public class EditorLayoutTests
{
    [Theory]
    [InlineData(600, 376)]
    [InlineData(960, 540)]
    [InlineData(1440, 800)]
    [InlineData(1920, 980)]
    public void The_initial_dock_leaves_room_for_the_view_and_the_property_controls(float width, float height)
    {
        var space = new Vector2(width, height);
        var panels = EditorDock.Bounds(EditorDock.DefaultLayout(true, space), new(0, 0, width, height));
        Assert.True(panels[EditorDock.Viewport].Z >= 320);
        Assert.True(panels[EditorDock.Inspector].Z >= 240);
        Assert.True(panels[EditorDock.Hierarchy].Z >= 190);
        Assert.InRange(panels[EditorDock.Assets].W, 152, 270);
        Assert.Equal(panels[EditorDock.Assets], panels[EditorDock.SourceControl]);
        if (width < 760) Assert.Equal(panels[EditorDock.Hierarchy], panels[EditorDock.Inspector]);
        else Assert.True(panels[EditorDock.Inspector].X > panels[EditorDock.Viewport].X);
    }

    [Theory]
    [InlineData(480, 224)]
    [InlineData(640, 300)]
    [InlineData(960, 320)]
    public void Short_windows_share_the_center_dock_instead_of_clipping_the_tree_and_assets(float width, float height)
    {
        var panels = EditorDock.Bounds(EditorDock.DefaultLayout(true, new(width, height)), new(0, 0, width, height));
        Assert.Equal(panels[EditorDock.Viewport], panels[EditorDock.Assets]);
        Assert.Equal(panels[EditorDock.Assets], panels[EditorDock.SourceControl]);
        Assert.Equal(height, panels[EditorDock.Hierarchy].W);
        Assert.Equal(height, panels[EditorDock.Inspector].W);
        Assert.NotEqual(panels[EditorDock.Hierarchy], panels[EditorDock.Viewport]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_default_layout_puts_the_asset_browser_along_the_bottom(bool sourceControlOpen)
    {
        var placed = EditorDock.Bounds(EditorDock.DefaultLayout(sourceControlOpen, new(1440, 800)), new Vector4(0, 0, 1, 1));

        var assets = placed[EditorDock.Assets];
        Assert.Equal(0, assets.X);
        Assert.Equal(1, assets.Z);
        Assert.Equal(1, assets.Y + assets.W, 5);
        foreach (var window in new[] { EditorDock.Hierarchy, EditorDock.Viewport, EditorDock.Inspector })
            Assert.True(placed[window].Y + placed[window].W <= assets.Y + 1e-5f, $"{window} should sit above the asset browser.");
        Assert.True(placed[EditorDock.Hierarchy].X < placed[EditorDock.Viewport].X);
        Assert.True(placed[EditorDock.Viewport].X < placed[EditorDock.Inspector].X);
        Assert.Equal(placed[EditorDock.Inspector], placed[EditorDock.History]);
        Assert.Equal(sourceControlOpen, placed.TryGetValue(EditorDock.SourceControl, out var sourceControl));
        if (sourceControlOpen) Assert.Equal(assets, sourceControl);
    }

    [Fact]
    public void A_layout_saved_before_the_current_default_resets_once()
    {
        const string saved = "[Window][Assets]\nDockId=0x00000006,0\n\n[Docking][Data]\nDockSpace ID=0xCABB77E6\n";

        Assert.True(EditorDock.NeedsReset(saved, savedVersion: 0));
        Assert.True(EditorDock.NeedsReset(null, EditorDock.LayoutVersion));
        Assert.True(EditorDock.NeedsReset("[Window][Assets]\n", EditorDock.LayoutVersion));
        Assert.False(EditorDock.NeedsReset(saved, EditorDock.LayoutVersion));
    }

    [Fact]
    public void Preferences_remember_the_layout_version()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vultured-preferences-{Guid.NewGuid():N}.json");
        try
        {
            Assert.Equal(0, EditorPreferences.Read(path).LayoutVersion);
            new EditorPreferences { LayoutVersion = EditorDock.LayoutVersion }.Save(path);
            Assert.Equal(EditorDock.LayoutVersion, EditorPreferences.Read(path).LayoutVersion);
        }
        finally { File.Delete(path); }
    }
}
