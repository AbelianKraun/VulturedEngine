namespace Vultured.Editor;

internal enum SceneBrush { None, Terrain, Texture, Tiles, Placement }

/// <summary>What the terrain brush does to the ground.</summary>
internal enum GroundBrush { Paint, Sculpt, Holes, Scatter }

/// <summary>The brush that takes the left mouse button in the scene view. Turning one on turns the others off.</summary>
internal sealed class SceneBrushes
{
    private bool _onForSculpting;

    public SceneBrush Active { get; private set; }
    public GroundBrush Ground { get; private set; }
    /// <summary>The tool of the tile palette while <see cref="Active"/> is the tile brush, otherwise null.</summary>
    public TileTool? Tile { get; private set; }

    public void Turn(SceneBrush brush, bool on)
    {
        if (!on && Active != brush) return;
        (Active, Tile, _onForSculpting) = (on ? brush : SceneBrush.None, null, false);
    }

    /// <summary>Takes a tool of the tile palette, or puts it down for null.</summary>
    public void Pick(TileTool? tool)
    {
        Turn(SceneBrush.Tiles, tool is not null);
        Tile = tool;
    }

    /// <summary>Chooses what the terrain brush does. Sculpting turns it on, and leaves it as it was when it ends.</summary>
    public void Use(GroundBrush ground, bool on)
    {
        if (!on && Ground != ground) return;
        Ground = on ? ground : GroundBrush.Paint;
        if (Ground == GroundBrush.Sculpt && Active != SceneBrush.Terrain)
        {
            Turn(SceneBrush.Terrain, on: true);
            _onForSculpting = true;
        }
        else if (Ground == GroundBrush.Paint && _onForSculpting) Turn(SceneBrush.Terrain, on: false);
    }

    /// <summary>The terrain is gone, or another scene is open.</summary>
    public void LeaveTerrain()
    {
        Turn(SceneBrush.Terrain, on: false);
        Ground = GroundBrush.Paint;
    }
}
