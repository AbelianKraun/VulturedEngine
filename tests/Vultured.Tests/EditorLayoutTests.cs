using System.Numerics;
using Vultured.Editor;

namespace Vultured.Tests;

public class EditorLayoutTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_default_layout_puts_the_asset_browser_along_the_bottom(bool sourceControlOpen)
    {
        var placed = EditorDock.Bounds(EditorDock.DefaultLayout(sourceControlOpen), new Vector4(0, 0, 1, 1));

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
