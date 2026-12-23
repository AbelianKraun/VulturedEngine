using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vultured.Editor;

internal enum CodeEditorKind { Automatic, VisualStudioCode, VisualStudio, Rider, Custom }

/// <summary>
/// The code editor that opens the user's scripts, kept per user and outside every project, so opening someone else's
/// project cannot choose what runs.
/// </summary>
/// <param name="Editor">Automatic takes the first one installed: Visual Studio, VS Code, then Rider.</param>
/// <param name="Command">For Custom: a program and its arguments, with {file}, {line}, {column} and {project} filled in.</param>
internal sealed record CodeEditorSettings(CodeEditorKind Editor = CodeEditorKind.Automatic, string Command = "")
{
    public static string UserPath => Path.Combine(EditorLogFile.Folder, "code-editor.json");

    public static CodeEditorSettings Read(string path)
    {
        if (!File.Exists(path)) return new();
        var settings = JsonSerializer.Deserialize<CodeEditorSettings>(Workspace.Read(path), Workspace.Json) ?? new();
        return settings.Command is null ? settings with { Command = "" } : settings;
    }

    public void Save(string path)
    {
        if (Editor == CodeEditorKind.Custom) CodeEditors.Split(Command);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Workspace.Write(path, JsonSerializer.Serialize(this, Workspace.Json));
    }
}

/// <summary>Finds the installed code editors and builds the user's own command.</summary>
internal static partial class CodeEditors
{
    public static string Label(CodeEditorKind kind) => kind switch
    {
        CodeEditorKind.VisualStudioCode => "VS Code",
        CodeEditorKind.VisualStudio => "Visual Studio",
        CodeEditorKind.Custom => "Custom command",
        _ => kind.ToString(),
    };

    /// <summary>The executable of <paramref name="kind"/>, or null when it is not installed.</summary>
    public static string? Find(CodeEditorKind kind) => kind switch
    {
        CodeEditorKind.Automatic => Find(CodeEditorKind.VisualStudio) ?? Find(CodeEditorKind.VisualStudioCode) ?? Find(CodeEditorKind.Rider),
        CodeEditorKind.VisualStudio => FindOnPath("devenv.exe") ?? FindVisualStudio(),
        CodeEditorKind.VisualStudioCode => FindCode(),
        CodeEditorKind.Rider => FindRider(),
        _ => null,
    };

    /// <summary>Which editor an executable is; Automatic for one this class does not know, which gets VS Code's arguments.</summary>
    public static CodeEditorKind KindOf(string executable) => Path.GetFileNameWithoutExtension(executable).ToLowerInvariant() switch
    {
        "devenv" => CodeEditorKind.VisualStudio,
        "rider" or "rider64" => CodeEditorKind.Rider,
        "code" => CodeEditorKind.VisualStudioCode,
        _ => CodeEditorKind.Automatic,
    };

    /// <summary>The user's command. The placeholders are filled in after it is split, so a path with spaces stays one argument.</summary>
    public static ProcessStartInfo Custom(Workspace project, string command, string? file, int line, int column)
    {
        var parts = Split(command);
        // Without a file there is only the project to open.
        var target = file ?? project.PathOnDisk;
        var start = new ProcessStartInfo(Fill(parts[0])) { WorkingDirectory = project.PathOnDisk };
        foreach (var part in parts.Skip(1)) start.ArgumentList.Add(Fill(part));
        return start;

        string Fill(string part) => Placeholder().Replace(part, match => match.Value switch
        {
            "{file}" => target,
            "{line}" => Math.Max(1, line).ToString(),
            "{column}" => Math.Max(1, column).ToString(),
            _ => project.PathOnDisk,
        });
    }

    /// <summary>Splits a command at its spaces, except inside double quotes.</summary>
    internal static string[] Split(string command)
    {
        var parts = Part().Matches(command).Select(match => match.Value.Replace("\"", "")).ToArray();
        if (parts.Length == 0 || parts[0].Length == 0) throw new ArgumentException("Enter the program to run, for example \"C:/Tools/editor.exe\" {file}:{line}.");
        if (command.Count(c => c == '"') % 2 != 0) throw new ArgumentException("The command has a quote that does not close.");
        return parts;
    }

    private static string? FindCode()
    {
        if (OperatingSystem.IsMacOS())
            return FindOnPath("code") ?? Existing("/Applications/Visual Studio Code.app/Contents/Resources/app/bin/code");
        if (!OperatingSystem.IsWindows()) return FindOnPath("code");
        if (FindOnPath("code.exe") is { } exe) return exe;
        if (FindOnPath("code.cmd") is { } cmd && Existing(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(cmd)!, "..", "Code.exe"))) is { } app)
            return app;
        return Existing(Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "Code.exe"))
            ?? Existing(Path.Combine(Folder(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code", "Code.exe"));
    }

    private static string? FindRider()
    {
        if (OperatingSystem.IsMacOS()) return FindOnPath("rider") ?? Existing("/Applications/Rider.app/Contents/MacOS/rider");
        if (!OperatingSystem.IsWindows()) return FindOnPath("rider") ?? FindOnPath("rider.sh");
        if (FindOnPath("rider64.exe") is { } exe) return exe;
        // The installer and JetBrains Toolbox name the folder after the version.
        foreach (var folder in new[] { Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                     Path.Combine(Folder(Environment.SpecialFolder.ProgramFiles), "JetBrains") })
            if (Directory.Exists(folder))
                foreach (var install in Directory.EnumerateDirectories(folder, "*Rider*").OrderDescending(StringComparer.OrdinalIgnoreCase))
                    if (Existing(Path.Combine(install, "bin", "rider64.exe")) is { } found) return found;
        return null;
    }

    private static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

    private static string? Existing(string path) => File.Exists(path) ? path : null;

    private static string? FindOnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Select(path => Path.Combine(path.Trim('"'), name)).FirstOrDefault(File.Exists);

    private static string? FindVisualStudio()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var installer = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var vswhere = Path.Combine(installer, "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(vswhere)) return null;
        var start = new ProcessStartInfo(vswhere) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var arg in new[] { "-latest", "-products", "*", "-find", @"Common7\IDE\devenv.exe" }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start);
        var path = process?.StandardOutput.ReadLine();
        return File.Exists(path) ? path : null;
    }

    [GeneratedRegex(@"\{(?:file|line|column|project)\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex("(?:[^\\s\"]|\"[^\"]*\"?)+")]
    private static partial Regex Part();
}
