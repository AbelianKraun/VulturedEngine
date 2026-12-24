namespace Vultured;

/// <summary>How much of a morph target shows, by the target's name. 0 is none and 1 is the shape as it was modelled.</summary>
public sealed record MorphWeight(string Target, float Weight);

/// <summary>A set of weights with a name, such as a smile, that a script plays with <see cref="MorphTargets.Play(string, float?, float)"/>.</summary>
public sealed record MorphExpression
{
    public string Name { get; init; } = "Expression";
    /// <summary>Seconds it takes to come and to go when the script does not say.</summary>
    public float Blend { get; init; } = 0.2f;
    /// <summary>The targets that the expression holds. The others stay as clips and settings have them.</summary>
    public MorphWeight[] Weights { get; init; } = [];
}

/// <summary>
/// Weights for the morph targets of the meshes on a node and below it, and the expressions that scripts play there. Targets go by
/// name, so one component serves a head, its teeth and its brows; a name that no mesh has does nothing.
/// </summary>
public sealed record MorphTargetsSettings
{
    /// <summary>Weights in place of those of the model. Clips, expressions and scripts change them while the game runs.</summary>
    public MorphWeight[] Weights { get; init; } = [];
    public MorphExpression[] Expressions { get; init; } = [];

    /// <exception cref="ArgumentException">A name is empty or repeats, or a number is not usable.</exception>
    internal void Validate()
    {
        Check(Weights, "The component");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var expression in Expressions ?? [])
        {
            if (string.IsNullOrWhiteSpace(expression.Name)) throw new ArgumentException("An expression needs a name.");
            if (!names.Add(expression.Name)) throw new ArgumentException($"There are two expressions called '{expression.Name}'.");
            if (!(expression.Blend >= 0 && float.IsFinite(expression.Blend))) throw new ArgumentException($"The expression '{expression.Name}' needs a blend time of 0 or more.");
            Check(expression.Weights, $"The expression '{expression.Name}'");
        }

        static void Check(MorphWeight[]? weights, string owner)
        {
            var targets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (target, weight) in weights ?? [])
            {
                if (string.IsNullOrWhiteSpace(target)) throw new ArgumentException($"{owner} has a weight without a target.");
                if (!targets.Add(target)) throw new ArgumentException($"{owner} has two weights for '{target}'.");
                if (!float.IsFinite(weight)) throw new ArgumentException($"{owner} needs a finite weight for '{target}'.");
            }
        }
    }
}
