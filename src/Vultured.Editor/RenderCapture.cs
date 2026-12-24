using System.Text.Json;
using Vultured.Testing;

namespace Vultured.Editor;

/// <summary>One picture of a capture.</summary>
/// <param name="View">The view it shows, such as main or front; every view of a contact sheet.</param>
/// <param name="Labels">With labels, the objects that are named in the picture; null for a contact sheet.</param>
internal sealed record RenderCaptureImage(string Output, string View, CaptureLabel[]? Labels = null);

/// <param name="Output">The first picture.</param>
internal sealed record RenderCaptureResult(string Output, string Scene, int Frames, bool Editor, string[] RenderStats, RenderCaptureImage[] Images);

/// <summary>What a process that captures views gets from the one that started it, as a JSON file.</summary>
/// <param name="Folder">Folder for the pictures, 0.png and on in the order of the views, and labels.json.</param>
internal sealed record CaptureSpec(string Scene, string[] Additive, int Frames, bool Validation, DebugView? DebugView, CaptureOptions Options, string Folder)
{
    public const string LabelFile = "labels.json";
    /// <summary>The language of the game, or null for the one it starts in.</summary>
    public string? Language { get; init; }

    public string Picture(int view) => Path.Combine(Folder, $"{view}.png");
}

internal static class RenderCapture
{
    public static async Task<object> Run(Workspace workspace, string? scene, string path, int frames, bool editor,
        bool validation, CancellationToken token, string[]? additive = null, DebugView? debugView = null, CaptureOptions? options = null, string? language = null)
    {
        if (frames is < 1 or > 600) throw new ArgumentException("Capture requires 1–600 frames.");
        var target = Path.GetFullPath(path, workspace.PathOnDisk);
        if (!Path.GetExtension(target).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Capture output must end with .png.");
        scene ??= workspace.Settings.StartupScene;
        if (options is { IsPlain: false })
        {
            if (editor) throw new ArgumentException("The editor window always shows its own view. Leave out editor to choose the camera.");
            return await RunViews(workspace, new(scene, additive ?? [], frames, validation, debugView, options, "") { Language = language }, target, token);
        }
        CheckFree([target]);
        // Only the editor can show a prefab on its own.
        editor |= ProjectAssets.IsPrefab(scene);
        var candidate = target + "." + Guid.NewGuid().ToString("N") + ".png";
        try
        {
            List<string> arguments = [editor ? "edit" : "play", workspace.PathOnDisk, scene,
                "--frames", frames.ToString(System.Globalization.CultureInfo.InvariantCulture), "--screenshot", candidate];
            if (validation) arguments.Add("--validation");
            if (language is not null) arguments.AddRange(["--language", language]);
            arguments.AddRange(DebugViewArguments(debugView));
            if (additive is { Length: > 0 })
            {
                foreach (var name in additive) Workspace.CheckName(name);
                arguments.Add("--additive");
                arguments.Add(string.Join(',', additive));
            }
            var diagnostics = await Launch(workspace, arguments, candidate, token);
            File.Move(candidate, target);
            return new RenderCaptureResult(target, scene, frames, editor, Stats(diagnostics), [new(target, editor ? "editor" : "main")]);
        }
        finally { File.Delete(candidate); }
    }

    /// <summary>Captures from chosen views, in a process of its own like every capture: an open editor and its scene view stay as they are.</summary>
    private static async Task<RenderCaptureResult> RunViews(Workspace workspace, CaptureSpec spec, string target, CancellationToken token)
    {
        var options = spec.Options;
        options.Check();
        foreach (var name in spec.Additive) Workspace.CheckName(name);
        var views = options.Views();
        var outputs = views.Length == 1 || options.ContactSheet ? [target]
            : views.Select(view => Path.Combine(Path.GetDirectoryName(target)!, $"{Path.GetFileNameWithoutExtension(target)}-{view.Replace(',', '_')}.png")).ToArray();
        CheckFree(outputs);
        var folder = Directory.CreateTempSubdirectory("vultured-capture-").FullName;
        try
        {
            spec = spec with { Folder = folder };
            var file = Path.Combine(folder, "spec.json");
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(spec, Workspace.Json), token);
            var labelFile = Path.Combine(folder, CaptureSpec.LabelFile);
            var diagnostics = await Launch(workspace, ["capture-views", workspace.PathOnDisk, file], labelFile, token);
            var labels = JsonSerializer.Deserialize<CaptureLabel[][]>(await File.ReadAllTextAsync(labelFile, token), Workspace.Json)!;
            RenderCaptureImage[] images;
            if (options.ContactSheet)
            {
                var sheet = CaptureView.ContactSheet([.. views.Select((_, view) => Picture.Load(spec.Picture(view)))]);
                PngEncoder.Save(target, sheet.Width, sheet.Height, sheet.Rgba);
                images = [new(target, string.Join("; ", views))];
            }
            else
            {
                for (var view = 0; view < views.Length; view++) File.Move(spec.Picture(view), outputs[view]);
                images = [.. views.Select((view, index) => new RenderCaptureImage(outputs[index], view, options.Labels ? labels[index] : null))];
            }
            return new(images[0].Output, spec.Scene, spec.Frames, false, Stats(diagnostics), images);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static void CheckFree(string[] outputs)
    {
        foreach (var output in outputs)
            if (File.Exists(output) || Directory.Exists(output)) throw new IOException($"Capture output already exists: {output}");
        Directory.CreateDirectory(Path.GetDirectoryName(outputs[0])!);
    }

    /// <summary>
    /// Bakes the Reflection probes of a saved scene in an editor process of its own, which only writes the pictures to a file.
    /// The scene then gets the bake, unless it changed meanwhile.
    /// </summary>
    public static async Task<object> BakeReflections(Workspace workspace, string scene, string? expectedRevision, bool validation, CancellationToken token)
    {
        var file = workspace.Load(scene);
        var revision = expectedRevision ?? file.Revision;
        if (new ReflectionProbes().Refresh([file.Scene]).Items.Count == 0)
            throw new ArgumentException($"'{scene}' has no visible Reflection probe. Add one with component_set first.");
        var output = Path.Combine(Path.GetTempPath(), $"vultured-{Guid.NewGuid():N}.probes");
        try
        {
            // The editor closes by itself when it is done; the frame count only ends a run that hangs.
            List<string> arguments = ["edit", workspace.PathOnDisk, scene, "--frames", "20000", "--bake-reflections", output];
            if (validation) arguments.Add("--validation");
            var diagnostics = await Launch(workspace, arguments, output, token);
            var bytes = await File.ReadAllBytesAsync(output, token);
            var pictures = ReflectionBake.Read(new MemoryStream(bytes)).Pictures;
            var key = workspace.SaveBake(scene, "probes", bytes);
            return workspace.Edit(scene, revision, target =>
            {
                target.Baking = target.Baking with { ReflectionAsset = key };
                return new
                {
                    asset = key, bytes = bytes.Length, renderStats = Stats(diagnostics),
                    probes = SceneEditing.Traverse(target.Root).Where(node => pictures.Any(picture => picture.Id == BakeIds.Of(node)))
                        .Select(node => new { node.Id, node.Name, resolution = pictures.First(picture => picture.Id == BakeIds.Of(node)).Size }).ToArray(),
                };
            });
        }
        finally { File.Delete(output); }
    }

    /// <summary>Runs this program with <paramref name="arguments"/> and returns its log, once it wrote <paramref name="output"/>.</summary>
    private static async Task<string> Launch(Workspace workspace, IEnumerable<string> arguments, string output, CancellationToken token)
    {
        var (exitCode, diagnostics) = await EditorProcess.Run(workspace.PathOnDisk, arguments, token);
        if (exitCode != 0 || !File.Exists(output))
            throw new InvalidOperationException(diagnostics.Length == 0 ? "The renderer did not produce its output." : diagnostics);
        return diagnostics;
    }

    private static string[] Stats(string diagnostics) => diagnostics.Split('\n').Select(line => line.Trim())
        .Where(line => line.Contains("Last frame:", StringComparison.Ordinal) || line.Contains("validation errors:", StringComparison.Ordinal)).ToArray();

    /// <summary>Lit counts too: it overrides a debug view that a script of the scene sets.</summary>
    internal static string[] DebugViewArguments(DebugView? view) => view is { } asked ? ["--debug-view", asked.ToString()] : [];
}
