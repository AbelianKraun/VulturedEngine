using System.Numerics;

namespace Vultured;

/// <summary>
/// What a recorder of the whole scene keeps besides the state of the nodes. These values never change, so frames share them
/// until something else is there.
/// </summary>
internal sealed record SceneMoment(GroundMoment? Ground, StoryMoment Story)
{
    public static SceneMoment Of(AppServices app) =>
        new(app.Terrain.Heightfield is { } field ? new(field.Sculpt, app.Terrain.EditLayers is TerrainEditLayer[] { Length: > 0 } layers ? layers : null, field.Samples, field.CellSize, field.Origin) : null, app.Story.Moment());

    /// <summary>About how many bytes it takes that the one before it does not.</summary>
    public int Bytes(SceneMoment? before) =>
        this == before ? 0 : 96 + (Ground == before?.Ground ? 0 : 48 + TerrainSculpt.NewBytes(before?.Ground?.Sculpt, Ground?.Sculpt) + LayerBytes(before?.Ground?.Layers, Ground?.Layers)) + (Story == before?.Story ? 0 : 160);

    private static int LayerBytes(TerrainEditLayer[]? before, TerrainEditLayer[]? now)
    {
        if (now is null || ReferenceEquals(before, now)) return 0;
        var bytes = 24 + now.Length * 8;
        foreach (var layer in now)
        {
            var old = Array.Find(before ?? [], other => other.Id == layer.Id);
            if (!ReferenceEquals(old, layer)) bytes += 160 + TerrainSculpt.NewBytes(old?.Sculpt, layer.Sculpt) + (ReferenceEquals(old?.Brushes, layer.Brushes) ? 0 : 48 * (layer.Brushes?.Length ?? 0));
        }
        return bytes;
    }

    public void Show(AppServices app)
    {
        // A terrain that was replaced or resized since has other samples, which these heights do not fit.
        if (Ground is { } then && app.Terrain.Heightfield is { } field && (field.Samples, field.CellSize, field.Origin) == (then.Samples, then.CellSize, then.Origin))
            app.Terrain.Return(then.Sculpt, then.Layers);
        app.Story.Show(Story);
    }
}

/// <summary>The sculpting and the edit layers of the terrain, and the ground it was made on.</summary>
internal sealed record GroundMoment(TerrainSculpt? Sculpt, TerrainEditLayer[]? Layers, int Samples, float CellSize, Vector2 Origin);
