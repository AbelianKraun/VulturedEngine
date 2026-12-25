using System.Text.Json;
using Vultured.Player;

namespace Vultured.Editor;

/// <summary>The recorded play sessions of a project.</summary>
internal static class SessionFiles
{
    /// <summary>Where the editor records. It does not go into source control.</summary>
    public const string Folder = "Library/Sessions";
    /// <summary>The recordings that tests play, in the Tests folder.</summary>
    public const string TestFolder = "Recordings";

    /// <summary>The files, newest first.</summary>
    public static FileInfo[] List(Workspace project)
    {
        var folder = new DirectoryInfo(Path.Combine(project.PathOnDisk, Folder));
        return folder.Exists ? [.. folder.EnumerateFiles("*" + SessionRecording.Extension).OrderByDescending(file => file.LastWriteTimeUtc)] : [];
    }

    /// <summary>A free file for a recording that starts now in <paramref name="scene"/>.</summary>
    public static string New(Workspace project, string scene) => Free(project, $"{Path.GetFileName(scene)} {DateTime.Now:yyyy-MM-dd HH-mm-ss}");

    public static string Free(Workspace project, string name)
    {
        var path = Path.Combine(project.PathOnDisk, Folder, name + SessionRecording.Extension);
        for (var number = 2; File.Exists(path); number++) path = Path.Combine(project.PathOnDisk, Folder, $"{name} {number}{SessionRecording.Extension}");
        return path;
    }

    /// <param name="recording">A name in <see cref="Folder"/>, with or without the extension, or a path that is absolute or relative to the project.</param>
    public static string Find(Workspace project, string recording)
    {
        var named = recording.EndsWith(SessionRecording.Extension, StringComparison.OrdinalIgnoreCase) ? recording : recording + SessionRecording.Extension;
        var listed = Path.Combine(project.PathOnDisk, Folder, named);
        if (File.Exists(listed)) return listed;
        var path = Path.GetFullPath(named, project.PathOnDisk);
        return File.Exists(path) ? path : throw new FileNotFoundException($"There is no recording '{recording}'. Use session_list to see them.");
    }

    /// <summary>Reads a file, also one that a game still records into.</summary>
    public static SessionRecording Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return SessionRecording.Load(stream);
    }
}

/// <summary>A file in <see cref="SessionFiles.Folder"/>. One that does not read has an error instead of a recording.</summary>
internal sealed record SessionEntry(string Path, SessionRecording? Recording, string Error);

/// <summary>Reads the recordings of a project, and each finished one only again when its file changes.</summary>
internal sealed class SessionList
{
    private Dictionary<string, (long Length, DateTime Written, SessionEntry Entry)> _finished = [];

    /// <summary>The recordings, newest first.</summary>
    public SessionEntry[] Read(Workspace project)
    {
        var finished = new Dictionary<string, (long Length, DateTime Written, SessionEntry Entry)>();
        var entries = SessionFiles.List(project).Select(file =>
        {
            if (_finished.TryGetValue(file.FullName, out var known) && (known.Length, known.Written) == (file.Length, file.LastWriteTimeUtc))
            {
                finished.Add(file.FullName, known);
                return known.Entry;
            }
            try
            {
                var entry = new SessionEntry(file.FullName, SessionFiles.Read(file.FullName), "");
                if (entry.Recording!.IsComplete) finished.Add(file.FullName, (file.Length, file.LastWriteTimeUtc, entry));
                return entry;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { return new SessionEntry(file.FullName, null, error.Message); }
        }).ToArray();
        _finished = finished;
        return entries;
    }
}

/// <summary>What a process that plays a recording without a window gets from the one that started it, as a JSON file.</summary>
/// <param name="TrimAt">Where the rest of the recording becomes one of its own, in <paramref name="Output"/>.</param>
/// <param name="Result">File for the <see cref="SessionReport"/>.</param>
internal sealed record SessionSpec(string Recording, string? Assembly, string Saves, string Result, double? TrimAt = null, string? Output = null, bool Validation = false);

/// <summary>How a recording played without a window ended.</summary>
/// <param name="Divergence">For a replay the first frame that went another way. For a trim the first moment at which the short recording is visibly elsewhere than the long one.</param>
/// <param name="Error">What ended the game early, or null.</param>
internal sealed record SessionReport(bool Finished, double Seconds, long Frames, string? Divergence, string[] Problems, string? Error = null)
{
    public bool Matches => Finished && Divergence is null && Error is null;
}

/// <summary>Plays recordings of a project in a process of its own, with the scenes and scripts as they are on the disk.</summary>
internal static class SessionRunner
{
    /// <summary>What starting the game may take, besides the recording.</summary>
    private const double StartSeconds = 180;

    /// <param name="last">Seconds at the end that go into the new recording <paramref name="output"/>, or null to only replay.</param>
    public static async Task<SessionReport> Run(Workspace project, string recording, CancellationToken token, double? last = null, string? output = null, bool validation = false)
    {
        var length = SessionFiles.Read(recording).Duration;
        double? at = null;
        if (last is { } seconds)
        {
            if (!(seconds > 0) || seconds >= length) throw new ArgumentException(FormattableString.Invariant($"The recording is {length:0.0} s long. Keep less than that."));
            at = length - seconds;
        }
        var artifact = await new ScriptSources(project).Compile(token);
        var work = Directory.CreateTempSubdirectory("vultured-session-").FullName;
        try
        {
            var library = Path.Combine(work, "Game.dll");
            if (artifact.Assembly is { } assembly) await File.WriteAllBytesAsync(library, assembly, token);
            var spec = new SessionSpec(recording, artifact.Assembly is null ? null : library, Directory.CreateDirectory(Path.Combine(work, "Saves")).FullName,
                Path.Combine(work, "result.json"), at, output, validation);
            var file = Path.Combine(work, "spec.json");
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(spec, Workspace.Json), token);
            var (exitCode, log) = await EditorProcess.Run(project.PathOnDisk, ["run-session", project.PathOnDisk, file], token,
                TimeSpan.FromSeconds(StartSeconds + length * 4), muted: true);
            if (File.Exists(spec.Result)) return JsonSerializer.Deserialize<SessionReport>(await File.ReadAllTextAsync(spec.Result, token), Workspace.Json)!;
            throw new InvalidOperationException((exitCode is null ? "The replay took too long and was stopped." : $"The replay ended with code {exitCode}.") + Environment.NewLine + log);
        }
        finally { WorkFolder.Delete(work); }
    }

    /// <summary>Plays the recording in this process and writes how it ended.</summary>
    public static int RunSpec(Workspace project, string file)
    {
        var spec = JsonSerializer.Deserialize<SessionSpec>(File.ReadAllText(file), Workspace.Json)!;
        var recording = SessionFiles.Read(spec.Recording);
        var options = new ApplicationOptions
        {
            Title = project.Settings.Name, Width = Math.Max(16, recording.Width), Height = Math.Max(16, recording.Height),
            Samples = (project.Settings.Window ?? new()).Samples, VSync = false, Visible = false, Validation = spec.Validation,
        };
        using var player = Create(project, recording.Scene, spec.Assembly is null ? null : File.ReadAllBytes(spec.Assembly), options, new FileSaveStorage(spec.Saves), new(spec.Output, recording, spec.TrimAt));
        string? error = null;
        var code = 0;
        try { code = player.Run(); }
        catch (Exception failure) { error = failure.GetBaseException().Message; }
        if (code != 0) error ??= "Vulkan validation reported errors.";
        string[] problems = [.. player.Player.Problems.All.Where(problem => problem.Level >= LogLevel.Warning).Select(problem => problem.Message)];
        var session = player.Session;
        var report = spec.TrimAt is null
            ? new SessionReport(session.Result?.Finished == true, session.Result?.Seconds ?? 0, session.Result?.Frames ?? 0, session.Result?.Divergence?.ToString(), problems, error)
            : new SessionReport(session.Last?.IsComplete == true, session.Last?.Duration ?? 0, session.Last?.Frames ?? 0, session.Drift?.ToString(), problems, error);
        File.WriteAllText(spec.Result, JsonSerializer.Serialize(report, Workspace.Json));
        return 0;
    }

    private static PlayerApp Create(Workspace project, string scene, byte[]? scripts, ApplicationOptions options, ISaveStorage saves, PlayerSession session)
    {
        var settings = project.Settings;
        var assets = new ProjectAssets(project.Assets);
        return new(assets, scene, project.ListScenes(), name => PlayableScene.Load(project, assets, name), scripts, options, saves, layers: settings.Layers, input: settings.Input,
            actions: project.ReadInputMap(settings), audio: settings.Audio, playerOptions: settings.StartOptions(),
            quality: settings.Quality?.Tiers, localization: project.ReadLocalization(settings), session: session);
    }
}
