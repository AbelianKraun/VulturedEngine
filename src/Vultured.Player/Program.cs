using Vultured;
using Vultured.Player;

Log.Sink = (level, message) => Console.Error.WriteLine($"[{level}] {message}");
try
{
    using var package = new GamePackage(new PackageFolder(AppContext.BaseDirectory));
    var settings = package.Settings;
    int? frames = null;
    string? shot = null;
    string? checkNative = null;
    string? scene = null;
    string? record = null;
    string? inputScript = null;
    SessionRecording? replay = null;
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
            case "--input-script" when i + 1 < args.Length: inputScript = args[++i] is var script && File.Exists(script) ? File.ReadAllText(script) : script; break;
            case "--record" when i + 1 < args.Length: record = args[++i]; break;
            case "--replay" when i + 1 < args.Length:
                using (var stream = File.OpenRead(args[++i])) replay = SessionRecording.Load(stream);
                break;
            default: throw new ArgumentException($"Unexpected option '{args[i]}'.");
        }
    }
    if (replay is not null && record is not null) throw new ArgumentException("Record a session or replay one, not both.");
    _ = package.StartScene(replay?.Scene ?? scene);

    if (checkNative is not null)
    {
        foreach (var name in settings.Scenes)
        {
            using var data = package.Pack.Open(PlayerPackage.SceneEntry(name));
            _ = CookedDocument.ReadScene(data);
        }
        using var physics = new Vultured.Physics.PhysicsWorld();
        if (physics.Advance(physics.FixedDeltaTime) != 1) throw new InvalidOperationException("PhysX did not step.");
        using var video = new VideoDecoder(checkNative);
        using var frame = video.ReadVideo() ?? throw new InvalidDataException("FFmpeg returned no video frame.");
        Log.Info($"Native check passed for {settings.Scenes.Length} scenes, one PhysX step and a {frame.Width}x{frame.Height} video frame.");
        return 0;
    }
    var temporary = Directory.CreateTempSubdirectory("vultured-player-");
    try
    {
        using var player = package.CreateApp(temporary.FullName, FileSaveStorage.ForGame(settings.Company, settings.Name),
            new PlayerRun(scene, frames, shot, validation, record, replay, inputScript));
        var code = player.Run();
        return replay is null || player.Session.Result is { Matches: true } ? code : 1;
    }
    finally { temporary.Delete(recursive: true); }
}
catch (UnsupportedGpuException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}
