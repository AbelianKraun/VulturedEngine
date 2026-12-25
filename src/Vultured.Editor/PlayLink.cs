using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vultured.Editor;

/// <summary>
/// The line from the command line to the editor that has a project open: a named pipe of this user on this computer. Every
/// connection carries one JSON line with a command and one with its answer.
/// </summary>
internal sealed class PlayLink : IDisposable
{
    /// <summary>A command that waits for the editor's main thread.</summary>
    public sealed class Call(string command, JsonElement arguments)
    {
        private readonly TaskCompletionSource<string> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Command => command;
        public JsonElement Arguments => arguments;

        /// <summary>What a command that takes several frames remembers of its start.</summary>
        public long? StartedAt { get; set; }
        /// <summary>This call started the game and waits until it runs.</summary>
        public bool Starting { get; set; }

        internal Task<string> Answered => _answer.Task;
        public void Answer(object result) => _answer.TrySetResult(JsonSerializer.Serialize(new { result }, Compact));
        public void Fail(string message) => _answer.TrySetResult(JsonSerializer.Serialize(new { error = message }, Compact));
    }

    private static readonly JsonSerializerOptions Compact = new(Workspace.Json) { WriteIndented = false };
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<Call> _calls = new();
    private readonly NamedPipeServerStream _first;

    /// <summary>Listens for the project. Throws an <see cref="IOException"/> when another editor already does.</summary>
    public PlayLink(string project)
    {
        _first = Listen(project, PipeOptions.FirstPipeInstance);
        _ = Serve(project);
    }

    public bool TryTake(out Call call) => _calls.TryDequeue(out call!);

    private static NamedPipeServerStream Listen(string project, PipeOptions first = PipeOptions.None) => new(NameOf(project), PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | first);

    private static string NameOf(string project)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project));
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        return "vultured-editor-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..16];
    }

    private async Task Serve(string project)
    {
        var pipe = _first;
        try
        {
            while (true)
            {
                await pipe.WaitForConnectionAsync(_stop.Token);
                _ = Talk(pipe);
                pipe = Listen(project);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException) { pipe.Dispose(); }
    }

    private async Task Talk(NamedPipeServerStream pipe)
    {
        try
        {
            using var reader = new StreamReader(pipe, leaveOpen: true);
            if (await reader.ReadLineAsync(_stop.Token) is not { } line) return;
            string answer;
            try
            {
                using var request = JsonDocument.Parse(line);
                var call = new Call(request.RootElement.GetProperty("command").GetString()!, request.RootElement.GetProperty("arguments").Clone());
                _calls.Enqueue(call);
                answer = await call.Answered.WaitAsync(_stop.Token);
            }
            catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                answer = JsonSerializer.Serialize(new { error = "Expected a command and its arguments." }, Compact);
            }
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(answer + "\n"), _stop.Token);
        }
        // The caller gave up, or the editor closes.
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
        finally { await pipe.DisposeAsync(); }
    }

    /// <summary>Runs a command in the editor that has <paramref name="project"/> open.</summary>
    public static async Task<JsonElement> Send(string project, string command, JsonElement arguments, CancellationToken token)
    {
        await using var pipe = new NamedPipeClientStream(".", NameOf(project), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(TimeSpan.FromSeconds(3), token); }
        catch (TimeoutException) { throw new InvalidOperationException("No editor has this project open. Start one with 'edit <project>'."); }
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { command, arguments }, Compact) + "\n"), token);
        using var reader = new StreamReader(pipe, leaveOpen: true);
        var line = await reader.ReadLineAsync(token) ?? throw new InvalidOperationException("The editor closed before it answered.");
        using var answer = JsonDocument.Parse(line);
        return answer.RootElement.TryGetProperty("error", out var error) ? throw new InvalidOperationException(error.GetString())
            : answer.RootElement.GetProperty("result").Clone();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _first.Dispose();
    }
}
