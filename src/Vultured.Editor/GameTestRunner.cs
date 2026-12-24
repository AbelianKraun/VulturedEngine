using System.Text.Json;
using Vultured.Testing;

namespace Vultured.Editor;

/// <param name="Filter">Part of the name of a test, in any case; null for every test.</param>
/// <param name="Scene">Only tests that start in this scene.</param>
/// <param name="Names">Only the tests with exactly these names, for the editor.</param>
/// <param name="Output">The results folder, absolute or relative to the project.</param>
/// <param name="Update">Writes the reference pictures instead of comparing with them.</param>
/// <param name="TimeLimit">Seconds, in place of the limit that each test sets.</param>
internal sealed record GameTestOptions(string? Filter = null, string? Scene = null, IReadOnlyCollection<string>? Names = null, string? Output = null,
    bool Update = false, bool Validation = false, double? TimeLimit = null);

/// <summary>What a process that runs one test gets from the one that started it, as a JSON file.</summary>
/// <param name="Assembly">File of the compiled scripts and tests.</param>
/// <param name="Folder">The folder for the files of the test, relative to <paramref name="Output"/>.</param>
/// <param name="Saves">An empty folder for the save games.</param>
/// <param name="Result">File for the <see cref="GameTestResult"/>.</param>
internal sealed record GameTestSpec(GameTestCase Test, string Scene, string Assembly, string Output, string Folder, string Saves, string Result, bool Update, bool Validation)
{
    public void Write(GameTestResult result) => File.WriteAllText(Result, JsonSerializer.Serialize(result, Workspace.Json));
}

/// <summary>Runs the tests in the Tests folder of a project, each in a process of its own.</summary>
internal static class GameTestRunner
{
    /// <summary>The folder of the reference pictures, in Tests.</summary>
    public const string ReferenceFolder = "References";
    public const string DefaultOutput = "Library/TestResults";
    /// <summary>What starting the game and loading its scene may take, besides the limit of the test.</summary>
    private const double StartSeconds = 180;

    private static readonly char[] Reserved = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    /// <summary>Compiles the project with its tests and lists them by name.</summary>
    /// <exception cref="ScriptCompileException">The scripts or the tests do not compile.</exception>
    public static async Task<(GameTestCase[] Tests, byte[] Assembly)> Discover(Workspace workspace, CancellationToken token)
    {
        var sources = new ScriptSources(workspace);
        if (sources.ListTests().Length == 0) return ([], []);
        var artifact = await sources.CompileTests(token);
        return (Find(artifact.Assembly!), artifact.Assembly!);
    }

    // In a method of its own, so no local keeps the assembly loaded.
    private static GameTestCase[] Find(byte[] assembly)
    {
        var scripts = new ScriptAssembly(assembly);
        try { return GameTestCase.Find(scripts.Defined); }
        finally { scripts.Unload(); }
    }

    public static string SceneOf(Workspace workspace, GameTestCase test) => test.Scene ?? workspace.Settings.StartupScene;

    public static GameTestCase[] Select(IEnumerable<GameTestCase> tests, string startup, GameTestOptions options) => [.. tests.Where(test =>
        (options.Filter is null || test.Name.Contains(options.Filter, StringComparison.OrdinalIgnoreCase))
        && (options.Scene is null || (test.Scene ?? startup).Equals(options.Scene, StringComparison.OrdinalIgnoreCase))
        && (options.Names is null || options.Names.Contains(test.Name)))];

    /// <param name="progress">Told about each test as it ends.</param>
    /// <param name="found">What <see cref="Discover"/> returned, or null to compile now.</param>
    /// <exception cref="ArgumentException">No test matches.</exception>
    public static async Task<GameTestReport> Run(Workspace workspace, GameTestOptions options, CancellationToken token, Action<GameTestResult>? progress = null,
        (GameTestCase[] Tests, byte[] Assembly)? found = null)
    {
        if (options.TimeLimit is { } limit && (!double.IsFinite(limit) || limit is <= 0 or > 86400))
            throw new ArgumentException("The time limit must be from 0 to 86400 seconds.");
        var (all, assembly) = found ?? await Discover(workspace, token);
        if (all.Length == 0) throw new ArgumentException($"The project has no tests. Add a class that derives from {nameof(GameTest)} to its {ScriptSources.TestRoot} folder.");
        var tests = Select(all, workspace.Settings.StartupScene, options);
        if (tests.Length == 0) throw new ArgumentException("No test matches. Use tests_list to see them.");

        var output = Path.GetFullPath(options.Output ?? DefaultOutput, workspace.PathOnDisk);
        Directory.CreateDirectory(output);
        using var hold = Hold(output);
        // Results of an earlier run must not pass for this one's if it stops half way.
        File.Delete(Path.Combine(output, GameTestReport.JsonFile));
        File.Delete(Path.Combine(output, GameTestReport.JUnitFile));
        var temporary = Directory.CreateTempSubdirectory("vultured-tests-").FullName;
        try
        {
            var library = Path.Combine(temporary, "Game.dll");
            await File.WriteAllBytesAsync(library, assembly, token);
            var results = new List<GameTestResult>();
            foreach (var test in tests)
            {
                var result = await RunOne(workspace, test with { TimeLimit = options.TimeLimit ?? test.TimeLimit }, library, output, temporary, options, token);
                results.Add(result);
                progress?.Invoke(result);
            }
            var report = GameTestReport.Create(output, results);
            report.Write(workspace.Settings.Name);
            return report;
        }
        finally
        {
            try { Directory.Delete(temporary, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Log.Warning($"Could not delete '{temporary}': {error.Message}"); }
        }
    }

    private static FileStream Hold(string output)
    {
        try { return new(Path.Combine(output, ".running"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException) { throw new InvalidOperationException($"Another test run is writing to '{output}'. Wait for it, or choose another output folder."); }
    }

    private static async Task<GameTestResult> RunOne(Workspace workspace, GameTestCase test, string assembly, string output, string temporary,
        GameTestOptions options, CancellationToken token)
    {
        var folder = string.Concat(test.Name.Select(c => Reserved.Contains(c) ? '_' : c));
        var results = Path.Combine(output, folder);
        if (Directory.Exists(results)) Directory.Delete(results, recursive: true);
        Directory.CreateDirectory(results);
        var work = Directory.CreateDirectory(Path.Combine(temporary, folder)).FullName;
        var spec = new GameTestSpec(test, SceneOf(workspace, test), assembly, output, folder, Directory.CreateDirectory(Path.Combine(work, "Saves")).FullName,
            Path.Combine(work, "result.json"), options.Update, options.Validation);
        var file = Path.Combine(work, "spec.json");
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(spec, Workspace.Json), token);

        var (exitCode, log) = await EditorProcess.Run(workspace.PathOnDisk, ["run-test", workspace.PathOnDisk, file], token,
            TimeSpan.FromSeconds(test.TimeLimit + StartSeconds), muted: true);
        var logFile = Path.Combine(folder, "log.txt");
        await File.WriteAllTextAsync(Path.Combine(output, logFile), log, token);
        var result = File.Exists(spec.Result)
            ? JsonSerializer.Deserialize<GameTestResult>(await File.ReadAllTextAsync(spec.Result, token), Workspace.Json)!
            : new(test.Name, spec.Scene, GameTestOutcome.Error, 0, 0, exitCode is null
                ? FormattableString.Invariant($"The game did not start within {StartSeconds} s.")
                : $"The game ended with code {exitCode} before the test did. See the log.", [], "", null, []);
        return result with
        {
            Log = Portable(logFile), Capture = result.Capture is { } capture && File.Exists(Path.Combine(output, capture)) ? Portable(capture) : null,
            Images = [.. result.Images.Select(image => image with { Actual = Portable(image.Actual), Reference = Portable(image.Reference), Diff = Portable(image.Diff) })],
        };
    }

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(path))]
    private static string? Portable(string? path) => path?.Replace('\\', '/');
}
