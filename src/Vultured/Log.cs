namespace Vultured;

public enum LogLevel { Debug, Info, Warning, Error }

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

    private static void WriteToConsole(LogLevel level, string message)
    {
        var writer = level >= LogLevel.Warning ? Console.Error : Console.Out;
        writer.WriteLine($"[{level}] {message}");
    }
}
