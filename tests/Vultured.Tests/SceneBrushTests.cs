using Vultured.Editor;

namespace Vultured.Tests;

public sealed class SceneBrushTests
{
    [Fact]
    public void Ending_to_sculpt_leaves_the_terrain_brush_as_it_was_before()
    {
        var brushes = new SceneBrushes();
        brushes.Use(GroundBrush.Sculpt, on: true);
        Assert.Equal((SceneBrush.Terrain, GroundBrush.Sculpt), (brushes.Active, brushes.Ground));
        brushes.Use(GroundBrush.Sculpt, on: false);
        Assert.Equal((SceneBrush.None, GroundBrush.Paint), (brushes.Active, brushes.Ground));

        // By way of holes too.
        brushes.Use(GroundBrush.Sculpt, on: true);
        brushes.Use(GroundBrush.Holes, on: true);
        Assert.Equal(SceneBrush.Terrain, brushes.Active);
        brushes.Use(GroundBrush.Holes, on: false);
        Assert.Equal(SceneBrush.None, brushes.Active);

        brushes.Turn(SceneBrush.Terrain, on: true);
        brushes.Use(GroundBrush.Sculpt, on: true);
        brushes.Use(GroundBrush.Sculpt, on: false);
        Assert.Equal((SceneBrush.Terrain, GroundBrush.Paint), (brushes.Active, brushes.Ground));
    }

    [Fact]
    public void Only_one_brush_takes_the_scene_view()
    {
        var brushes = new SceneBrushes();
        Action[] others =
        [
            () => brushes.Turn(SceneBrush.Terrain, on: true), () => brushes.Use(GroundBrush.Sculpt, on: true),
            () => brushes.Turn(SceneBrush.Texture, on: true), () => brushes.Pick(TileTool.Fill),
        ];
        foreach (var other in others)
        {
            brushes.Turn(SceneBrush.Placement, on: true);
            Assert.Equal((SceneBrush.Placement, (TileTool?)null), (brushes.Active, brushes.Tile));
            other();
            Assert.NotEqual(SceneBrush.Placement, brushes.Active);
            brushes.LeaveTerrain();
        }

        // Putting down a tool that is not in hand leaves the brush that is.
        brushes.Turn(SceneBrush.Texture, on: true);
        brushes.Pick(null);
        brushes.Turn(SceneBrush.Placement, on: false);
        Assert.Equal(SceneBrush.Texture, brushes.Active);
    }

    [Fact]
    public void Leaving_the_terrain_puts_its_brush_down_with_all_its_uses()
    {
        var brushes = new SceneBrushes();
        brushes.Turn(SceneBrush.Terrain, on: true);
        brushes.Use(GroundBrush.Scatter, on: true);
        brushes.LeaveTerrain();
        Assert.Equal((SceneBrush.None, GroundBrush.Paint), (brushes.Active, brushes.Ground));
    }
}
