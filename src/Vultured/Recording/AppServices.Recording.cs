#if !VULTURED_BROWSER
using Vultured.Physics;
#endif

namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>Reads a <c>.replay</c> file of the project, to play with <see cref="Replay"/>. Name it in a string literal of the script, so that an export packs it.</summary>
    /// <exception cref="InvalidDataException">It is not a replay file, or it is damaged.</exception>
    public Recording LoadReplay(string assetPath)
    {
        using var stream = OpenAsset(assetPath);
        return Recording.Load(stream);
    }

#if VULTURED_BROWSER
    /// <summary>The browser has no project folder to write to, so this always throws. <see cref="Recording.Save"/> writes to any stream.</summary>
    /// <exception cref="NotSupportedException">Always, in the browser.</exception>
    public string SaveReplay(Recording recording, string assetPath) =>
        throw new NotSupportedException($"The browser has no file system: '{assetPath}' cannot be saved. Save replays from the desktop player.");

    /// <inheritdoc cref="SaveReplay"/>
    public string SaveClip(Recording recording, string assetPath, GltfExportSettings? settings = null) =>
        throw new NotSupportedException($"The browser has no file system: '{assetPath}' cannot be saved. Save clips from the desktop player.");
#else
    /// <summary>Writes a recording to <c>Assets/</c><paramref name="assetPath"/> as a <c>.replay</c> file, replacing any file there, and returns the key that <see cref="LoadReplay"/> reads.</summary>
    public string SaveReplay(Recording recording, string assetPath)
    {
        ArgumentNullException.ThrowIfNull(recording);
        var (key, file) = NewAsset(assetPath, Recording.Extension);
        using var stream = File.Create(file);
        recording.Save(stream);
        return key;
    }

    /// <summary>
    /// Writes the recorded nodes and their movement to <c>Assets/</c><paramref name="assetPath"/> as a binary glTF with one
    /// clip named after the file, replacing any file there. It imports like any other model: place it, and play the clip with
    /// an Animator or a cutscene. At the origin it moves where the recording did. The nodes must still be in the scene.
    /// </summary>
    /// <param name="settings">What the model holds; clips the nodes play themselves are left out.</param>
    /// <returns>The key of the model.</returns>
    /// <exception cref="ArgumentException">None of the nodes is in the scene, or a ragdoll is recorded together with other nodes.</exception>
    public string SaveClip(Recording recording, string assetPath, GltfExportSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(recording);
        var export = new RecordedClip(this, _scene, recording).Export(System.IO.Path.GetFileNameWithoutExtension(assetPath), settings ?? new());
        var (key, file) = NewAsset(assetPath, ".glb");
        export.Save(file);
        return key;
    }

    /// <summary>Checks where a script wants to write under <c>Assets/</c> and makes the folder.</summary>
    private (string Key, string File) NewAsset(string assetPath, string extension)
    {
        ArgumentNullException.ThrowIfNull(assetPath);
        var key = assetPath.Replace('\\', '/');
        if (Path.IsPathRooted(key) || key.Split('/').Any(segment => segment is "" or "." or "..") || key.Contains('#')
            || !key.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Expected a {extension} path relative to Assets/, not '{assetPath}'.", nameof(assetPath));
        var file = AssetPath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        return (key, file);
    }
#endif
}
