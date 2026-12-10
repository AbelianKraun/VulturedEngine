using System.Numerics;
using Vultured;

internal sealed class ScatterStation : Behaviour
{
    internal Node[] Stamp(Heightfield field, Vector2 center) =>
        Scene.PaintScatter(field, center, 5, "Meadow shrubs", () => new("Shrub"),
            new(Spacing: 2, MinScale: 0.55f, MaxScale: 0.85f, AlignToNormal: true));
}
