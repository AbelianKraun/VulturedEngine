using System.Text.Json;
using Vultured;
using Vultured.Editor;

EditorLogFile.Open();
Log.Sink = (level, message) =>
{
    Console.Error.WriteLine($"[{level}] {message}");
    EditorLogFile.Write($"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}");
};
try
{
    switch (args.FirstOrDefault())
    {
        case "init" when args.Length is 2 or 3:
        {
            var workspace = new Workspace(args[1]);
            var settings = workspace.Initialize(args.Length == 3 ? args[2] : new DirectoryInfo(workspace.PathOnDisk).Name);
            new ScriptSources(workspace).Create("Rotate");
            ProjectIde.Generate(workspace);
            Output(settings);
            return 0;
        }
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
            _ = workspace.Settings;
            Output(await new EditorTools(workspace).Execute(args[2], json.RootElement, cancel.Token));
            return 0;
        }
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
            if (!edit && (scene is not null || flags.ContainsKey("--additive")))
                throw new ArgumentException("The launcher accepts --frames, --screenshot, --validation, --input-script and --size.");
            var recents = RecentProjects.ForUser();
            Workspace? workspace;
            if (edit) workspace = new Workspace(args[1]);
            else
            {
                using var launcher = new ProjectLauncher(
                    Options("Vultured Editor — Projects", flags, new ProjectWindow(1100, 680, 1)) with { ConfigureDebugFontAtlas = EditorFonts.Load },
                    recents.Read(), flags.GetValueOrDefault("--update-ready"));
                var result = launcher.Run();
                if (launcher.SelectedProject is null || result != 0) return result;
                workspace = launcher.SelectedProject;
                flags.Remove("--input-script");
            }
            while (workspace is not null)
            {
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
                    Options($"{settings.Name} — Vultured Editor", flags, settings.Window) with { ConfigureDebugFontAtlas = EditorFonts.Load },
                    AdditiveScenes(flags), playOnStart: flags.ContainsKey("--play-on-start"));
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
            var settings = workspace.Settings;
            var (scene, flags) = ReadOptions(args, 2);
            var artifact = await new ScriptSources(workspace).Compile(CancellationToken.None);
            var assets = new ProjectAssets(workspace.Assets);
            using var player = new PlayerApp(assets, scene ?? settings.StartupScene, workspace.ListScenes(), name =>
                {
                    // Same check as the editor's Play button and export, so a scene that cannot play there fails here too.
                    var loaded = workspace.Load(name).Scene;
                    ComponentEditing.ValidateScene(loaded, assets);
                    return loaded;
                }, artifact.Assembly,
                Options(settings.Name, flags, settings.Window), layers: settings.Layers, additive: AdditiveScenes(flags), input: settings.Input);
            return player.Run();
        }
        default:
            Console.WriteLine("""
                Vultured Editor
                  init <project-directory> [name]
                  launcher [--frames N] [--screenshot PATH] [--size WIDTHxHEIGHT] [--validation]
                  ide <project-directory>
                  edit <project-directory> [scene] [--additive Scene2,Scene3] [--play-on-start] [--input-script SCRIPT]
                  play <project-directory> [scene] [--additive Scene2,Scene3]
                  edit/play also accept [--frames N] [--screenshot PATH] [--size WIDTHxHEIGHT] [--validation]
                  tools
                  call <project-directory> <operation> ['{"argument":"value"}']
                  mcp <project-directory>
                  merge-scene <base> <ours> <theirs> <out>
                Run without arguments to open the project launcher.
                """);
            return args is ["help"] or ["--help"] or ["-h"] ? 0 : 2;
    }
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    var interactive = args.FirstOrDefault() is null or "edit" or "launcher" or "play" && !args.Contains("--frames");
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
        switch (value)
        {
            case "--play-on-start" when editor:
            case "--validation":
                flags.Add(value, null);
                break;
            case "--update-ready" when args is ["launcher", ..] && index + 1 < args.Length:
                flags.Add(value, args[++index]);
                break;
            case "--frames" or "--screenshot" or "--input-script" or "--size" or "--additive" when index + 1 < args.Length:
                flags.Add(value, args[++index]);
                break;
            default:
                if (scene is not null || value.StartsWith('-')) throw new ArgumentException($"Unexpected option '{value}'.");
                scene = value;
                break;
        }
    }
    return (scene, flags);
}

static string[] AdditiveScenes(Dictionary<string, string?> flags) =>
    flags.GetValueOrDefault("--additive")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

static ApplicationOptions Options(string title, Dictionary<string, string?> flags, ProjectWindow? window)
{
    var frames = flags.GetValueOrDefault("--frames");
    if (frames is not null && (!int.TryParse(frames, out var count) || count <= 0))
        throw new ArgumentException("--frames requires a positive integer.");
    window ??= new();
    if (flags.GetValueOrDefault("--size") is { } size)
    {
        if (size.Split('x') is not [var horizontal, var vertical] ||
            !int.TryParse(horizontal, out var width) || !int.TryParse(vertical, out var height) ||
            width <= 0 || height <= 0)
            throw new ArgumentException("--size requires WIDTHxHEIGHT in pixels.");
        window = window with { Width = width, Height = height };
    }
    var script = flags.GetValueOrDefault("--input-script");
    return new ApplicationOptions
    {
        Title = title, Width = window.Width, Height = window.Height, Samples = window.Samples, VSync = window.VSync,
        Validation = flags.ContainsKey("--validation"),
        FrameLimit = frames is null ? null : int.Parse(frames),
        Deterministic = frames is not null, ScreenshotPath = flags.GetValueOrDefault("--screenshot"),
        InputScript = script is not null && File.Exists(script) ? File.ReadAllText(script) : script,
    };
}
