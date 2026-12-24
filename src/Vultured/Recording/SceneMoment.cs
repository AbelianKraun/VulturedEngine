using System.Numerics;

namespace Vultured;

/// <summary>
/// What a recorder of the whole scene keeps besides the state of the nodes. These values never change, so frames share them
/// until something else is there.
/// </summary>
internal sealed record SceneMoment(GroundMoment? Ground, StoryMoment Story)
{
    public static SceneMoment Of(AppServices app) =>
        new(app.Terrain.Heightfield is { } field ? new(field.Sculpt, field.Samples, field.CellSize, field.Origin) : null, app.Story.Moment());

    /// <summary>About how many bytes it takes that the one before it does not.</summary>
    public int Bytes(SceneMoment? before) =>
        this == before ? 0 : 96 + (Ground == before?.Ground ? 0 : 48 + TerrainSculpt.NewBytes(before?.Ground?.Sculpt, Ground?.Sculpt)) + (Story == before?.Story ? 0 : 160);

    public void Show(AppServices app)
    {
        // A terrain that was replaced or resized since has other samples, which these heights do not fit.
        if (Ground is { } then && app.Terrain.Heightfield is { } field && (field.Samples, field.CellSize, field.Origin) == (then.Samples, then.CellSize, then.Origin))
            app.Terrain.Return(then.Sculpt);
        app.Story.Show(Story);
    }
}

/// <summary>The sculpting of the terrain, and the ground it was made on.</summary>
internal sealed record GroundMoment(TerrainSculpt? Sculpt, int Samples, float CellSize, Vector2 Origin);
