using System.Text.Json;

namespace Vultured.Player;

/// <summary>The files an export leaves beside its player, wherever the platform keeps them: a folder, or the assets of an app.</summary>
internal interface IPackageFiles
{
    /// <summary>Opens a file by its name in <see cref="PlayerPackage"/>. The caller disposes the stream. One that cannot seek
    /// is read into memory when it holds the asset pack.</summary>
    /// <exception cref="IOException">There is no such file.</exception>
    Stream Open(string name);
}

/// <summary>The files of an export for the desktop.</summary>
internal sealed class PackageFolder(string directory) : IPackageFiles
{
    public Stream Open(string name) => File.OpenRead(Path.Combine(directory, name));
}

/// <summary>What a host asks of one run of the game.</summary>
/// <param name="Scene">The scene to start with, or null for the build's own.</param>
/// <param name="Frames">Ends the run after so many frames, all of the same length.</param>
/// <param name="Record">Records the session into this file.</param>
/// <param name="Replay">Plays this recording and ends with it.</param>
internal sealed record PlayerRun(string? Scene = null, int? Frames = null, string? Screenshot = null, bool Validation = false, string? Record = null,
    SessionRecording? Replay = null, string? InputScript = null);

/// <summary>An exported game, open for reading.</summary>
internal sealed class GamePackage : IDisposable
{
    public PlayerSettings Settings { get; }
    public AssetPack Pack { get; }

    public GamePackage(IPackageFiles files)
    {
        using (var manifest = files.Open(PlayerPackage.Manifest))
            Settings = JsonSerializer.Deserialize<PlayerSettings>(manifest, Workspace.Json)
                ?? throw new InvalidDataException("Missing player settings.");
        Pack = new AssetPack(files.Open(PlayerPackage.Pack));
    }

    /// <exception cref="ArgumentException">The build has no such scene.</exception>
    public string StartScene(string? requested)
    {
        var scene = requested ?? Settings.Scene;
        return Settings.Scenes.Contains(scene, StringComparer.Ordinal)
            ? scene : throw new ArgumentException($"Scene '{scene}' is not included in this build.");
    }

    public Scene ReadScene(string name)
    {
        using var entry = Pack.Open(PlayerPackage.SceneEntry(name));
        var scene = CookedDocument.ReadScene(entry);
        BakeAssets.Load(scene, key => Pack.Open(PlayerPackage.BakeEntry(key)));
        return scene;
    }

    /// <summary>The compiled scripts, or null for a game without any.</summary>
    public byte[]? ReadScripts() => ReadEntry(PlayerPackage.Scripts);

    /// <summary>The SPIR-V the export compiled for a <see cref="ShaderCache.Key"/>, or null.</summary>
    public byte[]? ReadShader(string key) => ReadEntry(PackageEntries.ShaderEntry(key));

    /// <summary>Opens the window and loads the game into it.</summary>
    /// <param name="temporary">An empty folder for the media that must be files. The host deletes it after the run.</param>
    public PlayerApp CreateApp(string temporary, ISaveStorage saves, PlayerRun run)
    {
        ShaderCache.Packed = ReadShader;
        var startup = StartScene(run.Scene);
        var window = Settings.Window ?? new ProjectWindow();
        return new PlayerApp(new ProjectAssets(temporary, Pack), startup, Settings.Scenes, ReadScene, ReadScripts(), new ApplicationOptions
        {
            Title = Settings.Name, Width = run.Replay?.Width ?? window.Width, Height = run.Replay?.Height ?? window.Height, InputScript = run.InputScript, Samples = window.Samples,
            VSync = window.VSync, FrameLimit = run.Frames, ScreenshotPath = run.Screenshot, Validation = run.Validation,
            Deterministic = run.Frames is not null,
        }, saves, Settings.Icon, Settings.Layers, startup == Settings.Scene ? Settings.Additive : null, Settings.Splash, Settings.Input,
            Settings.InputActions, run is { Frames: null, Replay: null } ? window : null, Settings.Audio, Settings.Options, Settings.QualityTiers, Settings.Localization,
            run.Record is null && run.Replay is null ? null : new(run.Record, run.Replay));
    }

    public void Dispose() => Pack.Dispose();

    private byte[]? ReadEntry(string key)
    {
        if (!Pack.Contains(key)) return null;
        using var entry = Pack.Open(key);
        using var bytes = new MemoryStream();
        entry.CopyTo(bytes);
        return bytes.ToArray();
    }
}
