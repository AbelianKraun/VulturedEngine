namespace Vultured.Testing;

/// <summary>What runs the game of a test.</summary>
internal interface IGameTestHost
{
    Scene Scene { get; }
    AppServices App { get; }
    ScriptedInput Devices { get; }
    Task Load(string name, SceneLoadMode mode);
    /// <param name="file">Relative to the Tests folder.</param>
    SessionRecording LoadRecording(string file);
    Task<string> Capture(string file);
    Task MatchImage(string name, ImageTolerance tolerance);
}

/// <summary>Runs a test on the game loop: between two frames it resumes what the test awaits.</summary>
internal sealed class GameTestLoop
{
    public const int FramesPerSecond = 60;

    private sealed record Wait(long Due, Func<bool>? Condition, string What, double Timeout, TaskCompletionSource Completion);

    private readonly ScriptContext _context = new();
    private readonly List<Wait> _waits = [];
    private Task? _body;

    public long Frame { get; private set; }
    public bool Completed => _body?.IsCompleted == true;
    /// <summary>What ended the test early, or null when it passed or still runs.</summary>
    public Exception? Failure => _body is { IsCanceled: true } ? new TestFailedException("The test was cancelled.") : _body?.Exception?.InnerException;
    /// <summary>The condition the test waits for, or null.</summary>
    public string? Waiting => _waits.Find(wait => wait.Condition is not null)?.What;

    public static int ToFrames(double seconds) => double.IsFinite(seconds) && seconds is >= 0 and <= int.MaxValue / FramesPerSecond
        ? (int)Math.Round(seconds * FramesPerSecond)
        : throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "The time must be zero or a positive number of seconds.");

    public void Start(Func<Task> body)
    {
        using var _ = ScriptContext.Enter(_context);
        try { _body = body(); }
        catch (Exception error) { _body = Task.FromException(error); }
    }

    public Task Frames(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return count == 0 ? Task.CompletedTask : Add(new(Frame + count, null, "", 0, new()));
    }

    public Task Until(Func<bool> condition, double timeout, string what)
    {
        var frames = ToFrames(timeout);
        return condition() ? Task.CompletedTask : Add(new(Frame + frames, condition, what, timeout, new()));
    }

    private Task Add(Wait wait)
    {
        _waits.Add(wait);
        return wait.Completion.Task;
    }

    /// <summary>Tells the test that a frame has run.</summary>
    public void Advance()
    {
        Frame++;
        try { _context.Drain(); }
        // From an async void method, which no one awaits.
        catch (Exception error)
        {
            _body = Task.FromException(error);
            return;
        }
        // The continuations run inside the completion, in the context they were awaited in, and may add waits.
        using var _ = ScriptContext.Enter(_context);
        foreach (var wait in _waits.ToArray())
        {
            bool met;
            try { met = wait.Condition?.Invoke() ?? Frame >= wait.Due; }
            catch (Exception error)
            {
                _waits.Remove(wait);
                wait.Completion.SetException(error);
                continue;
            }
            if (!met && Frame < wait.Due) continue;
            _waits.Remove(wait);
            if (met) wait.Completion.SetResult();
            else wait.Completion.SetException(new TestFailedException(
                FormattableString.Invariant($"Waited {wait.Timeout} s in vain until {wait.What}.")));
        }
    }
}
