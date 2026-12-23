using System.Diagnostics;

namespace Vultured.Editor;

internal sealed record RenderCaptureResult(string Output, string Scene, int Frames, bool Editor, string[] RenderStats);

internal static class RenderCapture
{
    public static async Task<object> Run(Workspace workspace, string? scene, string path, int frames, bool editor,
        bool validation, CancellationToken token, string[]? additive = null, DebugView? debugView = null)
    {
        if (frames is < 1 or > 600) throw new ArgumentException("Capture requires 1–600 frames.");
        var target = Path.GetFullPath(path, workspace.PathOnDisk);
        if (!Path.GetExtension(target).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Capture output must end with .png.");
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("Capture output already exists.");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        scene ??= workspace.Settings.StartupScene;
        // Only the editor can show a prefab on its own.
        editor |= ProjectAssets.IsPrefab(scene);
        var candidate = target + "." + Guid.NewGuid().ToString("N") + ".png";
        try
        {
            List<string> arguments = [editor ? "edit" : "play", workspace.PathOnDisk, scene,
                "--frames", frames.ToString(System.Globalization.CultureInfo.InvariantCulture), "--screenshot", candidate];
            if (validation) arguments.Add("--validation");
            arguments.AddRange(DebugViewArguments(debugView));
            if (additive is { Length: > 0 })
            {
                foreach (var name in additive) Workspace.CheckName(name);
                arguments.Add("--additive");
                arguments.Add(string.Join(',', additive));
            }
            var diagnostics = await Launch(workspace, arguments, candidate, token);
            File.Move(candidate, target);
            return new RenderCaptureResult(target, scene, frames, editor, Stats(diagnostics));
        }
        finally { File.Delete(candidate); }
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
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = workspace.PathOnDisk,
        };
        foreach (var argument in arguments.Prepend(typeof(RenderCapture).Assembly.Location)) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the renderer.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            await Task.WhenAll(stdout, stderr);
            throw;
        }
        var diagnostics = (await stdout) + (await stderr);
        if (process.ExitCode != 0 || !File.Exists(output))
            throw new InvalidOperationException(diagnostics.Length == 0 ? "The renderer did not produce its output." : diagnostics);
        token.ThrowIfCancellationRequested();
        return diagnostics;
    }

    private static string[] Stats(string diagnostics) => diagnostics.Split('\n').Select(line => line.Trim())
        .Where(line => line.Contains("Last frame:", StringComparison.Ordinal) || line.Contains("validation errors:", StringComparison.Ordinal)).ToArray();

    /// <summary>Lit counts too: it overrides a debug view that a script of the scene sets.</summary>
    internal static string[] DebugViewArguments(DebugView? view) => view is { } asked ? ["--debug-view", asked.ToString()] : [];
}
