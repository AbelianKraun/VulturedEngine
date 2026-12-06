using System.Runtime.InteropServices;

namespace Vultured.Editor;

/// <summary>
/// Keeps the editor log in %LOCALAPPDATA%\Vultured Editor\editor.log, so a failure is still readable when the editor
/// was started from Explorer and nobody saw stderr. A fatal error also goes to editor-crash.log with its stack trace.
/// </summary>
internal static partial class EditorLogFile
{
    private static readonly Lock Gate = new();
    private static StreamWriter? _writer;

    private static readonly string AppData = Environment.GetEnvironmentVariable("VULTURED_LOCAL_APP_DATA")
        ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string Folder { get; } = Path.Combine(AppData, "Vultured Editor");

    public static string CrashPath => Path.Combine(Folder, "editor-crash.log");

    /// <summary>Opens editor.log, or editor-PID.log when another editor holds it; logging to disk is best effort.</summary>
    public static void Open()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            _writer = Create(Path.Combine(Folder, "editor.log"))
                ?? Create(Path.Combine(Folder, $"editor-{Environment.ProcessId}.log"));
            Write($"Vultured Editor started {DateTime.Now:yyyy-MM-dd HH:mm:ss}, arguments: {string.Join(' ', Environment.GetCommandLineArgs().Skip(1))}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Crash(e.ExceptionObject as Exception, gui: false);
    }

    public static void Write(string line)
    {
        lock (Gate)
        {
            try { _writer?.WriteLine(line); }
            catch (IOException) { }
        }
    }

    /// <summary>Records <paramref name="error"/> with its stack trace and, for an interactive session on Windows, shows it.</summary>
    public static void Crash(Exception? error, bool gui)
    {
        var text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {error}";
        Write("FATAL " + text);
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(CrashPath, text);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
        if (gui && OperatingSystem.IsWindows())
            MessageBox(0, $"{error?.Message}\n\nDetails: {CrashPath}", "Vultured Editor", 0x10);
    }

    private static StreamWriter? Create(string path)
    {
        try
        {
            return new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        }
        catch (IOException) { return null; }
    }

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint owner, string text, string caption, uint type);
}
