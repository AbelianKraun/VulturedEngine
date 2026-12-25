using System.Text.Json;

namespace Vultured.Editor;

/// <summary>
/// The file that a window shows. It tells when something else wrote it, and why it cannot be read, such as while another program
/// holds it. What the window has is then older than the file, so it must not be written.
/// </summary>
/// <param name="path">The file. The window reads it right after this.</param>
internal sealed class OpenFile(string path)
{
    private DateTime _stamp = File.GetLastWriteTimeUtc(path), _tried;
    private bool _held;
    private long _next;

    /// <summary>The pause before a file that is held is tried again. One that cannot be understood is read again once it changes.</summary>
    public TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Why the file as it is now cannot be read, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>Whether something else wrote the file since the window read or wrote it. Writing now would undo that.</summary>
    public bool Changed => File.Exists(path) && File.GetLastWriteTimeUtc(path) != _stamp;

    /// <summary>What the window says when it takes over a file that changed while it held an edit of its own.</summary>
    public static string Overtaken(string key) => $"{key} was changed by another program while you edited it. Undo brings back your version.";

    /// <summary>What a window says when it cannot write an edit because something else wrote the file first.</summary>
    public static InvalidOperationException Conflict(string key) => new($"{key} was changed by another program since you edited it, so it was not saved.");

    /// <summary>What the file holds: <paramref name="shown"/> as long as nothing else wrote it or it cannot be read.</summary>
    /// <param name="shown">What the window has, or null to read the file in any case.</param>
    public T? Read<T>(T? shown, Func<T> read) where T : class
    {
        var stamp = File.GetLastWriteTimeUtc(path);
        if (shown is not null && stamp == _stamp)
        {
            Error = null;
            return shown;
        }
        if (Error is not null && stamp == _tried && (!_held || Environment.TickCount64 < _next)) return shown;
        _tried = stamp;
        try
        {
            shown = read();
            (_stamp, Error) = (stamp, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or JsonException)
        {
            (_held, _next, Error) = (error is IOException or UnauthorizedAccessException, Environment.TickCount64 + (long)Pause.TotalMilliseconds, error.Message);
        }
        return shown;
    }

    /// <summary>The window wrote the file itself.</summary>
    public void Written() => (_stamp, Error) = (File.GetLastWriteTimeUtc(path), null);
}
