using System.Text.Json;
using Vultured;
using Vultured.Player;

Log.Sink = (level, message) => Console.Error.WriteLine($"[{level}] {message}");
try
{
    var package = AppContext.BaseDirectory;
    var settings = JsonSerializer.Deserialize<PlayerSettings>(File.ReadAllText(Path.Combine(package, PlayerPackage.Manifest)), Workspace.Json)
        ?? throw new InvalidDataException("Missing player settings.");
    int? frames = null;
    string? shot = null;
    string? checkNative = null;
    string? scene = null;
    var validation = settings.Configuration == "Debug";
    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--validation": validation = true; break;
            case "--check-native" when i + 1 < args.Length: checkNative = args[++i]; break;
            case "--frames" when i + 1 < args.Length && int.TryParse(args[i + 1], out var count) && count > 0:
                frames = count; i++; break;
            case "--screenshot" when i + 1 < args.Length: shot = args[++i]; break;
            case "--scene" when i + 1 < args.Length: scene = args[++i]; break;
            default: throw new ArgumentException($"Unexpected option '{args[i]}'.");
        }
    }
    var startup = scene ?? settings.Scene;
    if (!settings.Scenes.Contains(startup, StringComparer.Ordinal))
        throw new ArgumentException($"Scene '{startup}' is not included in this build.");

    using var pack = new AssetPack(Path.Combine(package, PlayerPackage.Pack));
    if (checkNative is not null)
    {
        foreach (var name in settings.Scenes)
        {
            using var data = pack.Open(PlayerPackage.SceneEntry(name));
            _ = CookedDocument.ReadScene(data);
        }
        using var physics = new Vultured.Physics.PhysicsWorld();
        if (physics.Advance(physics.FixedDeltaTime) != 1) throw new InvalidOperationException("PhysX did not step.");
        using var video = new VideoDecoder(checkNative);
        using var frame = video.ReadVideo() ?? throw new InvalidDataException("FFmpeg returned no video frame.");
        Log.Info($"Native check passed for {settings.Scenes.Length} scenes, one PhysX step and a {frame.Width}x{frame.Height} video frame.");
        return 0;
    }
    ShaderCache.Packed = key =>
    {
        var shader = PackageEntries.ShaderEntry(key);
        if (!pack.Contains(shader)) return null;
        using var entry = pack.Open(shader);
        using var spirv = new MemoryStream();
        entry.CopyTo(spirv);
        return spirv.ToArray();
    };
    byte[]? assembly = null;
    if (pack.Contains(PlayerPackage.Scripts))
    {
        using var entry = pack.Open(PlayerPackage.Scripts);
        using var buffer = new MemoryStream();
        entry.CopyTo(buffer);
        assembly = buffer.ToArray();
    }
    var window = settings.Window ?? new ProjectWindow();
    var temporary = Directory.CreateTempSubdirectory("vultured-player-");
    try
    {
        using var player = new PlayerApp(new ProjectAssets(temporary.FullName, pack), startup, settings.Scenes,
            name =>
            {
                using var entry = pack.Open(PlayerPackage.SceneEntry(name));
                var scene = CookedDocument.ReadScene(entry);
                BakeAssets.Load(scene, key => pack.Open(PlayerPackage.BakeEntry(key)));
                return scene;
            },
            assembly, new ApplicationOptions
            {
                Title = settings.Name, Width = window.Width, Height = window.Height, Samples = window.Samples,
                VSync = window.VSync, FrameLimit = frames, ScreenshotPath = shot, Validation = validation, Deterministic = frames is not null,
            }, FileSaveStorage.ForGame(settings.Company, settings.Name), settings.Icon, settings.Layers, startup == settings.Scene ? settings.Additive : null, settings.Splash, settings.Input, settings.InputActions,
            frames is null ? window : null, settings.Audio, settings.Options, settings.QualityTiers);
        return player.Run();
    }
    finally { temporary.Delete(recursive: true); }
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}
