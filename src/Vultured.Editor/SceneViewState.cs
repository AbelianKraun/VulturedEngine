using System.Text.Json;

namespace Vultured.Editor;

/// <summary>What the scene view shows. The window and the <c>scene_view</c> operation both read and write it.</summary>
internal sealed record SceneViewState
{
    internal const float MinimumPreviewWidth = 120, MaximumPreviewWidth = 1600;

    public DebugView DebugView { get; init; }
    /// <summary>Shows the App view beside the scene view while editing; in Play it always shows.</summary>
    public bool AppView { get; init; }
    /// <summary>Shows what the selected camera sees in a corner of the scene view.</summary>
    public bool CameraPreview { get; init; } = true;
    /// <summary>The camera node the preview keeps showing, whatever is selected.</summary>
    public Guid? PinnedCamera { get; init; }
    /// <summary>Width of the camera preview in points.</summary>
    public float PreviewWidth { get; init; } = 320;

    /// <summary>
    /// What a session begins with: the saved state, with the debug view <c>--debug-view</c> asked for. An automated run
    /// starts from the defaults, so that a capture does not depend on what someone left open.
    /// </summary>
    internal static SceneViewState AtStart(SceneViewFile file, bool automated, DebugView? asked)
    {
        var state = automated ? new() : file.Read();
        return asked is { } view ? state with { DebugView = view } : state;
    }

    /// <summary>The camera node to preview: the pinned one when this scene has it, or else the selected one.</summary>
    internal Node? PreviewNode(Node root, Guid? selected)
    {
        if (!CameraPreview) return null;
        return Find(PinnedCamera) ?? Find(selected);

        Node? Find(Guid? id) => id is null ? null
            : SceneEditing.Traverse(root).FirstOrDefault(node => node.Id == id && node.Runtime.Camera is not null);
    }

    /// <summary>
    /// The preview's picture: as wide as asked with the camera's own proportions, and at most
    /// <paramref name="fraction"/> of the scene view.
    /// </summary>
    internal static System.Numerics.Vector2 PreviewSize(float width, float aspect, System.Numerics.Vector2 view, float fraction = 0.6f)
    {
        width = MathF.Min(width, MathF.Min(view.X * fraction, view.Y * fraction * aspect));
        return new(MathF.Max(1, MathF.Floor(width)), MathF.Max(1, MathF.Floor(width / aspect)));
    }
}

/// <summary>
/// Library/SceneView.json: the state of a project's scene view, kept between sessions. An open editor notices when the
/// command line writes it.
/// </summary>
internal sealed class SceneViewFile(Workspace project)
{
    private readonly string _path = Path.Combine(project.PathOnDisk, "Library", "SceneView.json");

    /// <summary>When the file was last written, to notice another process writing it.</summary>
    public DateTime Stamp => File.GetLastWriteTimeUtc(_path);

    /// <summary>The saved state; the defaults when the file is missing or damaged.</summary>
    public SceneViewState Read()
    {
        try
        {
            var state = JsonSerializer.Deserialize<SceneViewState>(Workspace.Read(_path), Workspace.Json) ?? new();
            return state with
            {
                DebugView = Enum.IsDefined(state.DebugView) ? state.DebugView : DebugView.Lit,
                PreviewWidth = float.IsFinite(state.PreviewWidth)
                    ? Math.Clamp(state.PreviewWidth, SceneViewState.MinimumPreviewWidth, SceneViewState.MaximumPreviewWidth) : 320,
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    /// <summary>Saves what someone changed in the window. The debug view of <paramref name="asked"/> was for this session only.</summary>
    public void Save(SceneViewState state, DebugView? asked) => Write(state.DebugView == asked ? state with { DebugView = Read().DebugView } : state);

    public void Write(SceneViewState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        Workspace.Write(_path, JsonSerializer.Serialize(state, Workspace.Json));
    }
}
