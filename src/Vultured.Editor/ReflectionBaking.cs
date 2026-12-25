namespace Vultured.Editor;

// Bakes the pictures of the Reflection probes. The editor's own renderer takes them, one probe per frame, from the scene view.
internal sealed partial class EditorApp
{
    /// <summary>The first picture of a probe, and a second one in which the room's metal reflects the first.</summary>
    private const int BakePasses = 2;

    private sealed record ReflectionBakeRun(Scene Scene, string Name, string Snapshot, (ReflectionProbe Probe, int Start)[] Probes)
    {
        public float Progress => Probes.Sum(item => Math.Min(BakePasses, item.Probe.CaptureCount - item.Start)) / (float)(BakePasses * Probes.Length);
    }

    private ReflectionBakeRun? _reflectionBake;
    /// <summary>Where <c>--bake-reflections</c> writes the pictures; the editor then closes without changing the scene.</summary>
    private readonly string? _reflectionOutput;

    private void StartReflectionBake()
    {
        if (EditingPrefab) throw new InvalidOperationException("Close the prefab first: baked data belongs to a scene.");
        var probes = new ReflectionProbes().Refresh([_editScene]).Items.Select(item => (item.Probe, item.Probe.CaptureCount)).ToArray();
        if (probes.Length == 0) throw new InvalidOperationException("The scene has no visible Reflection probe. Add the component to an object first.");
        foreach (var (probe, _) in probes) probe.Retake();
        _reflectionBake = new(_editScene, _sceneName, SceneSerializer.Save(_editScene), probes);
        Renderer.BakingReflections = true;
        _bakeStatus = $"Baking reflection probes for {_sceneName}…";
    }

    private void CancelReflectionBake(string status)
    {
        foreach (var (probe, _) in _reflectionBake!.Probes) probe.Restore();
        EndReflectionBake(status);
    }

    private void EndReflectionBake(string status)
    {
        _reflectionBake = null;
        Renderer.BakingReflections = false;
        _bakeStatus = status;
    }

    private void UpdateReflectionBake()
    {
        if (_reflectionOutput is not null && _reflectionBake is null && Time.FrameCount == 1) StartReflectionBake();
        if (_reflectionBake is not { } run) return;
        if (!Editing)
        {
            // The pictures come from the scene view, which shows another scene now or one in motion.
            CancelReflectionBake("Play or another task stopped the bake. Bake again when you are back to editing.");
            return;
        }
        var changed = run.Scene != _editScene;
        if (!changed && run.Progress < 1) return;
        if (changed || run.Snapshot != SceneSerializer.Save(_editScene))
        {
            CancelReflectionBake("Scene changed while baking. Bake again to use the current scene.");
            return;
        }
        var bake = new ReflectionBake(Renderer.ReadReflectionPictures([.. run.Probes.Select(item => item.Probe)]));
        using var stream = new MemoryStream();
        bake.Write(stream);
        if (_reflectionOutput is { } output)
        {
            File.WriteAllBytes(output, stream.ToArray());
            EndReflectionBake("Reflection probes baked.");
            Window.Close();
            return;
        }
        EndReflectionBake("The reflection probes could not be saved.");
        Try(() =>
        {
            var key = _project.SaveBake(run.Name, "probes", stream.ToArray());
            Mutate("Bake reflection probes", () =>
            {
                _editScene.Reflections = bake;
                _editScene.Baking = _editScene.Baking with { ReflectionAsset = key };
            });
            _bakeStatus = "Reflection probes saved. Save the scene to keep their asset reference.";
        });
    }
}
