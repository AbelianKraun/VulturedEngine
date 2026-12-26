using System.Text.Json;
using Vultured;
using Vultured.Editor;

ConsoleOutput.UseUtf8();
// The log of these goes to the process that started them.
if (args is not ["run-test" or "run-session" or "capture-views" or "capture-frame", ..]) EditorLogFile.Open();
Log.Sink = (level, message) =>
{
    Console.Error.WriteLine($"[{level}] {message}");
    EditorLogFile.Write($"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}");
};
try
{
    switch (args.FirstOrDefault())
    {
        case "init" when args.Length >= 2 && !args[1].StartsWith('-'):
        {
            var named = args.Length >= 3 && !args[2].StartsWith("--", StringComparison.Ordinal);
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var index = named ? 3 : 2; index < args.Length; index += 2)
            {
                if (args[index] is not ("--template" or "--ref" or "--folder")) throw new ArgumentException($"Unexpected option '{args[index]}'.");
                if (index + 1 == args.Length) throw new ArgumentException($"{args[index]} needs a value.");
                if (!options.TryAdd(args[index], args[index + 1])) throw new ArgumentException($"{args[index]} is given twice.");
            }
            using var cancel = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
            var (workspace, source) = await ProjectTemplates.ForUser().Create(options.GetValueOrDefault("--template") ?? ProjectTemplates.Default,
                options.GetValueOrDefault("--ref"), options.GetValueOrDefault("--folder"), args[1],
                named ? args[2] : new DirectoryInfo(Path.GetFullPath(args[1])).Name, cancel.Token);
            if (source is not null) Log.Warning(source.Notice);
            ProjectIde.Generate(workspace);
            Output(workspace.Settings);
            return 0;
        }
        case "templates" when args.Length == 1:
            Output(ProjectTemplates.ForUser().List().Select(TemplateTools.Describe).ToArray());
            return 0;
        case "ide" when args.Length == 2:
        {
            var workspace = new Workspace(args[1]);
            _ = workspace.Settings;
            Console.WriteLine(ProjectIde.Generate(workspace, refresh: true));
            return 0;
        }
        case "tools" when args.Length == 1:
            Output(new EditorTools(new Workspace(".")).Schemas());
            return 0;
        case "call" when args.Length is 3 or 4:
        {
            using var cancel = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
            using var json = JsonDocument.Parse(args.Length == 4 ? args[3] : "{}");
            var workspace = new Workspace(args[1]);
            if (EditorTools.NeedsProject(args[2])) _ = workspace.Settings;
            var output = await new EditorTools(workspace).Execute(args[2], json.RootElement, cancel.Token);
            Output(output);
            return output is GameTestReport { Failed: > 0 } or SessionReport { Matches: false } ? 1 : 0;
        }
        case "run-test" when args.Length == 3:
            return TestApp.RunSpec(new Workspace(args[1]), args[2]);
        case "run-session" when args.Length == 3:
            return SessionRunner.RunSpec(new Workspace(args[1]), args[2]);
        case "capture-views" when args.Length == 3:
            return await CaptureApp.RunSpec(new Workspace(args[1]), args[2]);
        case "capture-frame" when args.Length == 3:
            return await FrameCaptureApp.RunSpec(new Workspace(args[1]), args[2]);
        case "mcp" when args.Length == 2:
            await new EditorTools(new Workspace(args[1])).Serve();
            return 0;
        case "merge-scene" when args.Length == 5:
        {
            var merged = SceneMerge.Merge(File.ReadAllText(args[1]), File.ReadAllText(args[2]), File.ReadAllText(args[3]));
            Workspace.Write(args[4], merged.Json);
            foreach (var conflict in merged.Conflicts) Console.Error.WriteLine(conflict);
            return merged.Conflicts.Count == 0 ? 0 : 1;
        }
        case "edit" when args.Length >= 2:
        case "launcher":
        case null:
        case "--frames":
        case "--validation":
        case "--screenshot":
        case "--input-script":
        case "--size":
        {
            var edit = args is ["edit", ..];
            var (scene, flags) = ReadOptions(args, edit ? 2 : args is ["launcher", ..] ? 1 : 0, editor: edit);
            if (!edit && (scene is not null || flags.ContainsKey("--additive") || flags.ContainsKey("--debug-view")))
                throw new ArgumentException("The launcher accepts --frames, --screenshot, --validation, --input-script and --size.");
            var recents = RecentProjects.ForUser();
            Workspace? workspace;
            if (edit) workspace = new Workspace(args[1]);
            else
            {
                using var launcher = new ProjectLauncher(
                    LaunchOptions.Create("Vultured Editor — Projects", flags, new ProjectWindow(1100, 680, 1)) with { ConfigureDebugFontAtlas = EditorFonts.Load },
                    recents, flags.GetValueOrDefault("--update-ready"));
                var result = launcher.Run();
                if (launcher.SelectedProject is null || result != 0) return result;
                workspace = launcher.SelectedProject;
                flags.Remove("--input-script");
            }
            while (workspace is not null)
            {
                ShaderCache.Directory = ProjectAssets.ShaderDirectory(workspace.PathOnDisk);
                var settings = workspace.Settings;
                var startup = scene ?? settings.StartupScene;
                workspace.Load(startup);
                ProjectIde.Generate(workspace, refresh: true);
                if (!flags.ContainsKey("--frames"))
                {
                    try { recents.Remember(workspace, settings); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        Log.Warning($"Could not save recent projects: {error.Message}");
                    }
                }
                var console = new EditorConsole();
                using var capture = console.Capture();
                using var editor = new EditorApp(workspace, startup, console,
                    LaunchOptions.Create($"{settings.Name} — Vultured Editor", flags, settings.Window, maximized: true) with { ConfigureDebugFontAtlas = EditorFonts.Load, FrameDebugger = true },
                    AdditiveScenes(flags), playOnStart: flags.ContainsKey("--play-on-start"),
                    bakeReflections: flags.GetValueOrDefault("--bake-reflections"), language: flags.GetValueOrDefault("--language"))
                { SessionFile = flags.GetValueOrDefault("--record") };
                var result = editor.Run();
                if (result != 0 || editor.NextProject is null) return result;
                workspace = editor.NextProject;
                scene = null;
                flags.Clear();
            }
            return 0;
        }
        case "play" when args.Length >= 2:
        {
            var workspace = new Workspace(args[1]);
            ShaderCache.Directory = ProjectAssets.ShaderDirectory(workspace.PathOnDisk);
            var settings = workspace.Settings;
            var (scene, flags) = ReadOptions(args, 2);
            if (flags.ContainsKey("--record") && flags.ContainsKey("--replay")) throw new ArgumentException("Use either --record or --replay.");
            foreach (var name in AdditiveScenes(flags).Prepend(scene ?? settings.StartupScene)) workspace.CheckScene(name);
            // The problems of the run stay in the project for problems_list and the editor.
            var file = new ProblemFile(workspace);
            ScriptArtifact artifact;
            try { artifact = await new ScriptSources(workspace).Compile(CancellationToken.None); }
            catch (ScriptCompileException error)
            {
                file.Update(error.Problems, ProblemOrigin.Compile);
                throw;
            }
            file.Update(artifact.Problems, ProblemOrigin.Compile);
            var assets = new ProjectAssets(workspace.Assets);
            PlayerSession? session = flags.GetValueOrDefault("--replay") is { } replay ? new(Replay: SessionFiles.Read(replay))
                : flags.GetValueOrDefault("--record") is { } record ? new(record) : null;
            using var player = new PlayerApp(assets, scene ?? settings.StartupScene, workspace.ListScenes(), name => PlayableScene.Load(workspace, assets, name), artifact.Assembly,
                LaunchOptions.Create(settings.Name, flags, settings.Window), EditorTools.SaveStorage(settings), layers: settings.Layers, additive: AdditiveScenes(flags), input: settings.Input,
                actions: workspace.ReadInputMap(settings),
                window: flags.ContainsKey("--frames") || flags.ContainsKey("--size") ? null : settings.Window ?? new(),
                audio: settings.Audio, playerOptions: settings.StartOptions(), quality: settings.Quality?.Tiers, localization: workspace.ReadLocalization(settings, flags.GetValueOrDefault("--language")),
                session: session);
            var problems = new ProblemList();
            using var watched = new PlayProblems(workspace, problems);
            watched.Begin(player.Player);
            try { return player.Run() is var code && session?.Replay is null || player.Session.Result is { Matches: true } ? code : 1; }
            catch (Exception error)
            {
                watched.Fail(error);
                throw;
            }
            finally
            {
                watched.Collect();
                file.Update(problems.Items(), ProblemOrigin.Play, ProblemOrigin.Report, ProblemOrigin.Renderer);
            }
        }
        default:
        {
            var asked = args is ["help"] or ["--help"] or ["-h"];
            (asked ? Console.Out : Console.Error).WriteLine("""
                Vultured Editor
                  init <project-directory> [name] [--template NAME | FOLDER | ZIP | GIT-URL] [--ref BRANCH | TAG | COMMIT] [--folder SUBFOLDER]
                  templates
                  launcher [--frames N] [--screenshot PATH] [--size WIDTHxHEIGHT] [--validation]
                  ide <project-directory>
                  edit <project-directory> [scene] [--additive Scene2,Scene3] [--play-on-start] [--input-script SCRIPT] [--record FILE]
                  play <project-directory> [scene] [--additive Scene2,Scene3]
                  play <project-directory> [--record FILE | --replay FILE]
                  edit/play also accept [--frames N] [--screenshot PATH | --capture-dir FOLDER] [--size WIDTHxHEIGHT] [--debug-view NAME] [--validation]
                  tools
                  call <project-directory> <operation> ['{"argument":"value"}']
                  mcp <project-directory>
                  merge-scene <base> <ours> <theirs> <out>
                Run without arguments to open the project launcher.
                """);
            return asked ? 0 : 2;
        }
    }
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    var interactive = !Console.IsErrorRedirected && args.FirstOrDefault() is null or "edit" or "launcher" or "play" && !args.Contains("--frames");
    EditorLogFile.Crash(error, gui: interactive);
    return 1;
}

static void Output(object result) => Console.WriteLine(JsonSerializer.Serialize(result, Workspace.Json));

static (string? Scene, Dictionary<string, string?> Flags) ReadOptions(string[] args, int offset, bool editor = false)
{
    string? scene = null;
    var flags = new Dictionary<string, string?>(StringComparer.Ordinal);
    for (var index = offset; index < args.Length; index++)
    {
        var value = args[index];
        bool? takesValue = value switch
        {
            "--validation" => false,
            "--play-on-start" when editor => false,
            "--bake-reflections" when editor => true,
            "--replay" when args[0] == "play" => true,
            "--record" when args[0] is "edit" or "play" => true,
            "--update-ready" when args[0] == "launcher" => true,
            "--frames" or "--screenshot" or "--capture-dir" or "--input-script" or "--size" or "--additive" or "--debug-view" or "--language" => true,
            _ => null,
        };
        if (takesValue is null)
        {
            if (scene is not null || value.StartsWith('-')) throw new ArgumentException($"Unexpected option '{value}'.");
            scene = value;
            continue;
        }
        if (takesValue == true && index + 1 == args.Length) throw new ArgumentException($"{value} needs a value.");
        if (!flags.TryAdd(value, takesValue == true ? args[++index] : null)) throw new ArgumentException($"{value} is given twice.");
    }
    return (scene, flags);
}

static string[] AdditiveScenes(Dictionary<string, string?> flags) =>
    flags.GetValueOrDefault("--additive")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
