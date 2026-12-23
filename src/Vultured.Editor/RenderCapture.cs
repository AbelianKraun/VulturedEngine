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
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = workspace.PathOnDisk,
            };
            foreach (var argument in new[] { typeof(RenderCapture).Assembly.Location, editor ? "edit" : "play",
                         workspace.PathOnDisk, scene, "--frames", frames.ToString(System.Globalization.CultureInfo.InvariantCulture),
                         "--screenshot", candidate })
                start.ArgumentList.Add(argument);
            if (validation) start.ArgumentList.Add("--validation");
            foreach (var argument in DebugViewArguments(debugView)) start.ArgumentList.Add(argument);
            if (additive is { Length: > 0 })
            {
                foreach (var name in additive) Workspace.CheckName(name);
                start.ArgumentList.Add("--additive");
                start.ArgumentList.Add(string.Join(',', additive));
            }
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
            if (process.ExitCode != 0 || !File.Exists(candidate))
                throw new InvalidOperationException(diagnostics.Length == 0 ? "The renderer did not produce a capture." : diagnostics);
            token.ThrowIfCancellationRequested();
            File.Move(candidate, target);
            var renderStats = diagnostics.Split('\n').Select(line => line.Trim())
                .Where(line => line.Contains("Last frame:", StringComparison.Ordinal) || line.Contains("validation errors:", StringComparison.Ordinal)).ToArray();
            return new RenderCaptureResult(target, scene, frames, editor, renderStats);
        }
        finally { File.Delete(candidate); }
    }

    /// <summary>Lit counts too: it overrides a debug view that a script of the scene sets.</summary>
    internal static string[] DebugViewArguments(DebugView? view) => view is { } asked ? ["--debug-view", asked.ToString()] : [];
}
