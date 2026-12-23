#if !VULTURED_BROWSER
using System.Text;
using System.Text.RegularExpressions;

#endif
namespace Vultured;

/// <summary>Where one game keeps its texts. A write either replaces the whole text or leaves the old one.</summary>
internal interface ISaveStorage
{
    /// <summary>For messages and tools: a folder on desktop, a key prefix in the browser.</summary>
    string Location { get; }
    /// <summary>The names under <paramref name="folder"/>, without it.</summary>
    string[] List(string folder);
    string? Read(string name);
    void Write(string name, string text);
    bool Delete(string name);
}
#if !VULTURED_BROWSER

/// <summary>One JSON file per name in the user's data folder, under the company and the game.</summary>
internal sealed class FileSaveStorage(string root) : ISaveStorage
{
    private const string Extension = ".json";

    public string Location { get; } = Path.GetFullPath(root);

    public static FileSaveStorage ForGame(string? company, string game)
    {
        var data = Environment.GetEnvironmentVariable("VULTURED_LOCAL_APP_DATA")
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new(Path.Combine(data, string.IsNullOrWhiteSpace(company) ? "" : SafeName(company), SafeName(game)));
    }

    /// <summary><paramref name="name"/> as a file or folder name that is valid on every desktop system.</summary>
    public static string SafeName(string name)
    {
        var safe = Regex.Replace(name.Trim(), @"[<>:""/\\|?*\x00-\x1f]", "-").TrimEnd('.', ' ');
        if (safe.Length == 0) safe = "App";
        return Regex.IsMatch(safe.Split('.')[0], @"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ? "App-" + safe : safe;
    }

    public string[] List(string folder)
    {
        var path = Path.Combine(Location, folder);
        return Directory.Exists(path)
            ? [.. Directory.GetFiles(path).Where(file => file.EndsWith(Extension, StringComparison.Ordinal)).Select(file => Path.GetFileNameWithoutExtension(file))]
            : [];
    }

    public string? Read(string name)
    {
        try { return File.ReadAllText(PathOf(name)); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    public void Write(string name, string text)
    {
        var path = PathOf(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(Encoding.UTF8.GetBytes(text));
                // Without this a power cut after the rename can leave an empty file under the final name.
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    public bool Delete(string name)
    {
        var path = PathOf(name);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        return true;
    }

    private string PathOf(string name) => Path.Combine(Location, name + Extension);
}
#endif
