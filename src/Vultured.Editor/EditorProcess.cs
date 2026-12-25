using System.Diagnostics;
using System.Text;

namespace Vultured.Editor;

/// <summary>How a run of this program ended.</summary>
/// <param name="ExitCode">Null when it was stopped because its time was up.</param>
internal sealed record EditorProcessResult(int? ExitCode, string Log);

/// <summary>Runs this program again as a process of its own, for work that needs a window or may crash.</summary>
internal static class EditorProcess
{
    /// <param name="timeout">After this the process and what it started are stopped. Without one it may take as long as it needs.</param>
    public static async Task<EditorProcessResult> Run(string folder, IEnumerable<string> arguments, CancellationToken token,
        TimeSpan? timeout = null, bool muted = false)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = folder,
            StandardOutputEncoding = ConsoleOutput.Utf8, StandardErrorEncoding = ConsoleOutput.Utf8,
        };
        if (muted) start.Environment["VULTURED_MUTE"] = "1";
        foreach (var argument in arguments.Prepend(typeof(EditorProcess).Assembly.Location)) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the renderer.");
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (timeout is { } time) limit.CancelAfter(time);
        var stopped = false;
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            stopped = true;
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
        }
        var log = await stdout + await stderr;
        token.ThrowIfCancellationRequested();
        return new(stopped ? null : process.ExitCode, log);
    }
}
