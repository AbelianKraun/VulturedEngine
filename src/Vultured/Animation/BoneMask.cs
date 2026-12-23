namespace Vultured;

/// <summary>How much each bone of a model follows an <see cref="AnimatorLayer"/>, from 0 to 1. Make one with <see cref="ModelInstance.CreateMask"/>.</summary>
public sealed class BoneMask
{
    private readonly AnimationRig _rig;

    internal BoneMask(AnimationRig rig)
    {
        _rig = rig;
        Weights = new float[rig.Count];
    }

    internal float[] Weights { get; }

    /// <summary>The weight of one bone.</summary>
    public float this[string bone] => Weights[Find(bone)];

    /// <summary>Sets the weight of <paramref name="bone"/> and, unless <paramref name="children"/> is false, of everything below it.</summary>
    /// <exception cref="ArgumentException">The model has no such bone.</exception>
    public BoneMask Set(string bone, float weight = 1, bool children = true)
    {
        if (!(weight is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(weight));
        var root = Find(bone);
        for (var node = 0; node < Weights.Length; node++)
            if (node == root || children && IsBelow(node, root)) Weights[node] = weight;
        return this;
    }

    private bool IsBelow(int node, int ancestor)
    {
        for (var parent = _rig.Parents[node]; parent >= 0; parent = _rig.Parents[parent])
            if (parent == ancestor) return true;
        return false;
    }

    private int Find(string bone) => _rig.Find(bone) is >= 0 and var index ? index
        : throw new ArgumentException($"The model has no bone '{bone}'.", nameof(bone));
}
