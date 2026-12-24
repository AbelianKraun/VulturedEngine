namespace Vultured;

public sealed partial class AppServices
{
    internal Func<string, ImportedModel> ModelReader { get; init; } = key => throw new FileNotFoundException($"No project is attached to read '{key}' from.");
#if !VULTURED_BROWSER
    internal Func<string, Material?>? KeyMaterial { get; init; }
#endif

    /// <summary>
    /// What an imported model holds: its triangles, materials, textures, skeletons, clips, variants, size and memory, and
    /// the notes of its import. The first call for an asset reads it.
    /// </summary>
    /// <param name="asset">Path relative to Assets, such as <c>Models/crate.glb</c>.</param>
    public ModelReport GetModelReport(string asset) => ModelReport.Create(ModelReader(asset));

    /// <summary>The material variants (KHR_materials_variants) of the models drawn by <paramref name="node"/> and the nodes below it.</summary>
    public IReadOnlyList<string> GetModelVariants(Node node) => ModelVariants.List(node, asset => ModelReader(asset).Variants);

    /// <summary>The variant the models under <paramref name="node"/> show, or null for their own materials.</summary>
    public string? GetModelVariant(Node node) => ModelVariants.Current(node);

    /// <summary>
    /// Draws the model under <paramref name="node"/> with one of its material variants, or with its own materials for null.
    /// Parts that show another material stay as they are. The variant is part of each Mesh Renderer's material key, so a
    /// save game keeps it.
    /// </summary>
    /// <exception cref="ArgumentException">No model below the node has the variant.</exception>
    public void SetModelVariant(Node node, string? variant)
    {
#if VULTURED_BROWSER
        ModelVariants.Set(node, variant, asset => ModelReader(asset).Variants, renderer => renderer.DrawsKey(null));
#else
        foreach (var renderer in ModelVariants.Set(node, variant, asset => ModelReader(asset).Variants, renderer => renderer.DrawsKey(KeyMaterial)))
            if (KeyMaterial?.Invoke(renderer.Settings.Material!) is { } material) renderer.Material = material;
#endif
    }
}
