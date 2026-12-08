using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Xml.Linq;
using Vultured.Editor;
using Silk.NET.Input;

namespace Vultured.Tests;

public sealed class EditorProjectTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured project tests ");

    [Fact]
    public void UpdatingProjectSettingsKeepsManifestFilename()
    {
        var project = NewProject("Sample App", demo: false);
        Assert.Equal(["Main Camera", "Sun"], project.Load("Main").Scene.Root.Children.Select(node => node.Name));
        project.CreateScene("Level2", demo: true);
        var original = project.ProjectFile;
        var previous = new ProjectSettings("Sample App", "Main", Window: new(800, 600, 1),
            Build: new(Version: "1.2.3", Scenes: ["Main", "Level2"]), Layers: new(["Default", "Player"], ["Enemy"]));
        File.WriteAllText(original, JsonSerializer.Serialize(previous, Workspace.Json));

        project.UpdateProject("New App", "2.0.0-beta.1", "Level2", new(1000, 800, 4), new() { ["Jump"] = Key.Space });
        var updated = new Workspace(project.PathOnDisk).Settings;
        Assert.Equal(original, project.ProjectFile);
        Assert.Equal("New App", updated.Name);
        Assert.Equal("2.0.0-beta.1", updated.ReleaseVersion);
        Assert.Equal("Level2", updated.StartupScene);
        Assert.Equal(Key.Space, updated.Input!["Jump"]);
        Assert.Equal(previous.Build!.Scenes, updated.Build!.Scenes);
        Assert.Equal(previous.Layers!.Names, updated.Layers!.Names);
    }

    [Fact]
    public void RecentsDeduplicateAndUseMostRecentName()
    {
        var first = NewProject("First");
        var second = NewProject("Second");
        var file = Path.Combine(_root.FullName, "Preferences", "recent.json");
        var recents = new RecentProjects(file);
        Assert.Empty(recents.Read());
        recents.Remember(first, first.Settings);
        recents.Remember(second, second.Settings);
        recents.Remember(first, first.Settings with { Name = "Renamed" });
        var saved = new RecentProjects(file).Read();
        Assert.Equal([("Renamed", first.PathOnDisk), ("Second", second.PathOnDisk)],
            saved.Select(entry => (entry.Name, entry.Folder)));
        Assert.All(saved, entry => Assert.NotNull(entry.LastOpened));
        Assert.True(saved[0].LastOpened >= saved[1].LastOpened);
    }

    [Fact]
    public void BindingsCanBeReadReplacedAndRemovedAtRuntime()
    {
        var bindings = new InputBindings(key => key == Key.Space);
        bindings.Set("Jump", Key.Enter);
        Assert.False(bindings.IsDown("Jump"));
        bindings.Set("Jump", Key.Space);
        Assert.Equal(Key.Space, bindings.Get("Jump"));
        Assert.True(bindings.IsDown("Jump"));
        Assert.True(bindings.Remove("Jump"));
        Assert.False(bindings.IsDown("Jump"));
        Assert.Throws<ArgumentException>(() => bindings.Set("Jump", Key.Unknown));
    }

    [Fact]
    public async Task GeneratedSolutionBuildsSameSourcesAndReportsSameCompilerErrors()
    {
        var project = NewProject("Script Sample");
        var solution = ProjectIde.Generate(project, useVulturedSource: false);
        var sources = new ScriptSources(project);
        sources.Create("Rotate");
        sources.Write("Nested/Probe.cs", """
            using Vultured;
            using Silk.NET.Input;

            public class Probe : Behaviour
            {
                private readonly List<Key> _keys = [Key.Space];
                public override void Start() => App.InputBindings.Set("Jump", _keys[0]);
            }
            """, overwrite: false);
        // A C# file outside Scripts belongs to neither build.
        File.WriteAllText(Path.Combine(project.PathOnDisk, "Ignored.cs"), "#error not a game script");
        using var timeout = new CancellationTokenSource(System.TimeSpan.FromMinutes(2));
        var built = await Build(solution, timeout.Token);
        Assert.True(built.ExitCode == 0, built.Output);
        var artifact = await sources.Compile(timeout.Token);
        var dll = Path.Combine(project.PathOnDisk, "bin", "Debug", "net11.0", "Vultured.Scripts.dll");
        var binaries = new[] { File.ReadAllBytes(dll), artifact.Assembly! };
        foreach (var bytes in binaries)
        {
            var assembly = new ScriptAssembly(bytes);
            try { Assert.Equal(["Probe", "Scripts.Rotate"], assembly.Types); }
            finally { assembly.Unload(); }
            using var pe = new PEReader(new MemoryStream(bytes));
            var pdb = pe.ReadDebugDirectory().Single(entry => entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb);
            using var provider = pe.ReadEmbeddedPortablePdbDebugDirectoryData(pdb);
            var reader = provider.GetMetadataReader();
            var paths = reader.Documents.Select(handle => reader.GetString(reader.GetDocument(handle).Name).Replace('\\', '/'));
            Assert.Contains(Path.Combine(project.Scripts, "Nested", "Probe.cs").Replace('\\', '/'), paths);
        }

        sources.Write("Nested/Bad.cs", "public class Bad { public MissingType Field; }", overwrite: false);
        var ideError = await Build(solution, timeout.Token);
        Assert.NotEqual(0, ideError.ExitCode);
        Assert.Contains("CS0246", ideError.Output);
        var runtimeError = await Assert.ThrowsAsync<InvalidOperationException>(() => sources.Compile(timeout.Token));
        Assert.Contains("CS0246", runtimeError.Message);
        Assert.Contains("Bad.cs", runtimeError.Message);
    }

    [Fact]
    public async Task A_behaviour_file_created_in_the_asset_browser_attaches_to_a_node()
    {
        var project = NewProject("Browser Script");
        var sources = new ScriptSources(project);
        Assert.Equal("Gameplay", sources.NewFolder("", "Gameplay"));
        sources.Create("Spinner", "Gameplay");
        Assert.Contains("Gameplay", sources.ListFolders());
        Assert.Contains("Gameplay/Spinner.cs", sources.List());

        var file = project.Load("Main");
        var cube = SceneEditing.Add(file.Scene, null, "Cube", "Crate");
        var refusal = Assert.Throws<InvalidOperationException>(() => ScriptSources.Attach(file.Scene, [cube], "Gameplay/Spinner.cs", []));
        Assert.Contains("compile", refusal.Message);

        using var timeout = new CancellationTokenSource(System.TimeSpan.FromMinutes(2));
        var artifact = await sources.Compile(timeout.Token);
        var assembly = new ScriptAssembly(artifact.Assembly);
        string[] types;
        try { types = assembly.Types; }
        finally { assembly.Unload(); }

        Assert.Equal("Scripts.Spinner", ScriptSources.Attach(file.Scene, [cube], "Gameplay/Spinner.cs", types));
        project.Save("Main", file.Scene, file.Revision);
        var saved = SceneEditing.Find(project.Load("Main").Scene, cube.Id);
        Assert.Equal(["Scripts.Spinner"], saved.Behaviours);
    }

    [Fact]
    public async Task GeneratedSolutionCanReferenceAndBuildVulturedSource()
    {
        var project = NewProject("Source Project");
        var solution = ProjectIde.Generate(project);
        var scriptProject = XDocument.Load(Path.Combine(project.PathOnDisk, "Scripts.csproj"));
        // Repository test runs have Vultured.csproj above the test output. Installed test binaries may not.
        Assert.Contains(scriptProject.Descendants("ProjectReference"), item =>
            ((string?)item.Attribute("Include"))?.EndsWith("Vultured.csproj", StringComparison.Ordinal) == true);
        new ScriptSources(project).Create("Move");
        using var timeout = new CancellationTokenSource(System.TimeSpan.FromMinutes(2));
        var built = await Build(solution, timeout.Token);
        Assert.True(built.ExitCode == 0, built.Output);
    }

    private Workspace NewProject(string name, bool demo = true)
    {
        var project = new Workspace(Path.Combine(_root.FullName, name));
        project.Initialize(name, demo);
        return project;
    }

    private static async Task<(int ExitCode, string Output)> Build(string solution, CancellationToken token)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(solution)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[] { "build", solution, "--disable-build-servers", "-p:NuGetAudit=false",
                     "-p:RestoreSources=" + Path.GetDirectoryName(solution) })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        return (process.ExitCode, (await stdout) + (await stderr));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
