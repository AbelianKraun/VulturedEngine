using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

/// <summary>
/// Saves in the page's localStorage (storage.js), one entry per name. The company and the game are part of every key,
/// because sites such as itch.io serve many games from one origin.
/// </summary>
internal sealed partial class WebSaveStorage(string? company, string game) : ISaveStorage
{
    public string Location { get; } = $"vultured/{Uri.EscapeDataString(company?.Trim() ?? "")}/{Uri.EscapeDataString(game.Trim())}/";

    public string[] List(string folder) => StorageKeys(Location + folder);
    public string? Read(string name) => StorageRead(Location + name);
    public void Write(string name, string text) => StorageWrite(Location + name, text);
    public bool Delete(string name) => StorageDelete(Location + name);

    /// <summary>The keys that start with <paramref name="prefix"/>, without it.</summary>
    [JSImport("storageKeys", "vulturedWeb")]
    private static partial string[] StorageKeys(string prefix);
    [JSImport("storageRead", "vulturedWeb")]
    private static partial string? StorageRead(string key);
    [JSImport("storageWrite", "vulturedWeb")]
    private static partial void StorageWrite(string key, string text);
    [JSImport("storageDelete", "vulturedWeb")]
    private static partial bool StorageDelete(string key);
}
