using System.Runtime.CompilerServices;

namespace Vultured;

/// <summary>How much of the ground at a point belongs to each terrain layer: <c>weights[layer]</c>, from 0 to 1, summing to 1.</summary>
[InlineArray(SplatMap.MaxLayers)]
public struct LayerWeights
{
    private float _first;

    /// <summary>The layer with the most weight; the first of them on a tie.</summary>
    public readonly int Dominant
    {
        get
        {
            var best = 0;
            for (var layer = 1; layer < SplatMap.MaxLayers; layer++)
                if (this[layer] > this[best]) best = layer;
            return best;
        }
    }
}
