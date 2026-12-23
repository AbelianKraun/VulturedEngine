namespace Vultured;

public enum LogLevel { Debug, Info, Warning, Error }

internal enum LogTopic { Game, Shader, Renderer }

/// <summary>What a log message is about.</summary>
/// <param name="Resolved">The message says that the problems of <paramref name="File"/> are fixed.</param>
internal sealed record LogContext(LogTopic Topic, Node? Node = null, string? File = null, Exception? Exception = null, bool Resolved = false);

/// <summary>Vultured-wide log. Replace <see cref="Sink"/> to route messages elsewhere.</summary>
public static class Log
{
    public static LogLevel MinimumLevel { get; set; } = LogLevel.Info;

    public static Action<LogLevel, string> Sink { get; set; } = WriteToConsole;

    public static void Debug(string message) => Write(LogLevel.Debug, message);
    public static void Info(string message) => Write(LogLevel.Info, message);
    public static void Warning(string message) => Write(LogLevel.Warning, message);
    public static void Error(string message) => Write(LogLevel.Error, message);

    public static void Write(LogLevel level, string message)
    {
        if (level >= MinimumLevel) Sink(level, message);
    }

    /// <summary>Messages a tool can trace to their cause, after they went to <see cref="Sink"/>. Any thread may raise it.</summary>
    internal static event Action<LogLevel, string, LogContext>? Traced;

    internal static void Write(LogLevel level, string message, LogContext context)
    {
        Write(level, message);
        Traced?.Invoke(level, message, context);
    }

    /// <summary>Logs an exception that ends here instead of stopping the game.</summary>
    internal static void Failure(Exception error, string? prefix = null) =>
        Write(LogLevel.Error, prefix + error, new(LogTopic.Game, Exception: error));

    private static void WriteToConsole(LogLevel level, string message)
    {
        var writer = level >= LogLevel.Warning ? Console.Error : Console.Out;
        writer.WriteLine($"[{level}] {message}");
    }
}
