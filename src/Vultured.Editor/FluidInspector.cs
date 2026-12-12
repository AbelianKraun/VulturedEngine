namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private void DrawFluidInspector()
    {
        var fluids = _editScene.Fluids;
        var enabled = fluids.Enabled;
        if (EditorWidgets.CheckProperty("Simulate liquid", ref enabled))
            Try(() => SetFluids(enabled ? "Enable liquid" : "Disable liquid", fluids with { Enabled = enabled }));
        var substeps = fluids.Substeps;
        DragEdit("fluid substeps", EditorWidgets.DragInt("Substeps", ref substeps, 0.05f, 1, 8),
            () => SetFluids(null, fluids with { Substeps = substeps }));
        var iterations = fluids.Iterations;
        DragEdit("fluid iterations", EditorWidgets.DragInt("Iterations", ref iterations, 0.1f, 1, 20),
            () => SetFluids(null, fluids with { Iterations = iterations }));
        var gravity = fluids.Gravity;
        DragEdit("fluid gravity", EditorWidgets.DragFloat3("Gravity (m/s²)", ref gravity, 0.05f),
            () => SetFluids(null, fluids with { Gravity = gravity }));
        var cap = fluids.MaxParticles;
        DragEdit("fluid particle cap", EditorWidgets.DragInt("Max particles", ref cap, 64, 0, FluidVolume.ParticleLimit * 4),
            () => SetFluids(null, fluids with { MaxParticles = cap }));
        var radius = fluids.SmoothingRadius;
        DragEdit("fluid smoothing radius", EditorWidgets.DragFloat("Surface smoothing (radii)", ref radius, 0.05f, 0, 8),
            () => SetFluids(null, fluids with { SmoothingRadius = radius }));
        var passes = fluids.SmoothingIterations;
        DragEdit("fluid smoothing passes", EditorWidgets.DragInt("Smoothing passes", ref passes, 0.05f, 1, 4),
            () => SetFluids(null, fluids with { SmoothingIterations = passes }));
    }

    private void SetFluids(string? undoName, FluidSceneSettings next)
    {
        next.Validate();
        if (undoName is null) _editScene.Fluids = next;
        else MutateSettings(undoName, () => _editScene.Fluids = next);
    }
}
