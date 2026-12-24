using Silk.NET.Input;
using Vultured;

/// <summary>
/// Writes its node and everything below it, as the player changed them, to a glTF file that Blender or this engine opens.
/// G does it in the game; another script calls <see cref="Export"/>. Settings hold the format, scale and texture size.
/// </summary>
internal sealed class ModelExportScript : Behaviour
{
    public string File = Path.Combine(Path.GetTempPath(), "vultured-export.glb");
    public GltfExportSettings Settings = new();

    private bool _held;

    public override void Update(Time time)
    {
        var held = Input.Keyboards.Count > 0 && Input.Keyboards[0].IsKeyPressed(Key.G);
        if (held && !_held) Export();
        _held = held;
    }

    public GltfExportReport Export()
    {
        var export = App.ExportGltf(Node, Settings);
        var report = export.Report;
        Log.Info(FormattableString.Invariant($"Exported {report.Meshes} meshes, {report.Triangles} triangles and {report.Materials} materials to {export.Save(File)[0]}."));
        foreach (var note in report.Notes) Log.Info($"Export: {note.Message}");
        return report;
    }
}
