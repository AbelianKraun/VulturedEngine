namespace Vultured;

/// <summary>Folders and free names for captured files.</summary>
internal static class CaptureFiles
{
#if VULTURED_BROWSER
    internal static string? Folder(CaptureFolder folder, string game, Func<string?>? saves, bool video) => null;
#else
    internal static string? Folder(CaptureFolder folder, string game, Func<string?>? saves, bool video)
    {
        if (folder == CaptureFolder.Saves && saves?.Invoke() is { } kept) return Path.Combine(kept, "Captures");
        var special = Environment.GetFolderPath(video ? Environment.SpecialFolder.MyVideos : Environment.SpecialFolder.MyPictures);
        // Linux without the desktop folders gives an empty name.
        if (special.Length == 0) special = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(special, FileSaveStorage.SafeName(game));
    }

    /// <summary>What a clip is called until it is complete.</summary>
    internal const string Unfinished = ".part";

    /// <summary>A path in <paramref name="directory"/> that nothing has yet, a clip in progress included. Makes the directory.</summary>
    /// <param name="extension">With its dot, or empty for a folder.</param>
    internal static string Free(string directory, string name, string extension)
    {
        System.IO.Directory.CreateDirectory(directory);
        name = FileSaveStorage.SafeName(name);
        var path = Path.Combine(directory, name + extension);
        for (var number = 2; File.Exists(path) || File.Exists(path + Unfinished) || System.IO.Directory.Exists(path); number++)
            path = Path.Combine(directory, $"{name} ({number}){extension}");
        return Path.GetFullPath(path);
    }
#endif
}
