using System.Text.Json;

namespace Vultured.Editor;

/// <summary>The UI owns the LRU. Workers only read files and produce immutable preview data.</summary>
internal sealed class AssetPreviewCache(int capacity = 256)
{
    private sealed record Entry(LinkedListNode<string> Node, Task<AssetPreview> Result);
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _recent = [];
    private readonly SemaphoreSlim _workers = new(2);
    internal static readonly AssetPreview Loading = new("Loading preview…");

    public void Clear()
    {
        _entries.Clear();
        _recent.Clear();
    }

    internal AssetPreview Get(string key, Func<string, AssetPreview> read)
    {
        if (_entries.TryGetValue(key, out var entry))
        {
            _recent.Remove(entry.Node);
            _recent.AddFirst(entry.Node);
            return entry.Result.IsCompletedSuccessfully ? entry.Result.Result : Loading;
        }
        // Don't enqueue thousands of stale requests while scrolling. Visible tiles retry next frame.
        if (!_workers.Wait(0)) return Loading;
        if (_entries.Count >= capacity)
        {
            _entries.Remove(_recent.Last!.Value);
            _recent.RemoveLast();
        }
        var work = Task.Run(() =>
        {
            try { return read(key); }
            catch (Exception error) when (error is not OutOfMemoryException) { return new AssetPreview(error.Message); }
            finally { _workers.Release(); }
        });
        _entries.Add(key, new(_recent.AddFirst(key), work));
        return Loading;
    }

    internal static AssetPreview Read(Workspace project, ProjectAssets assets, string key)
    {
        AssetPreview Generate() => AssetPreview.Read(assets, project.Prefabs, key);
        // A cooked image's name already fingerprints both the source bytes and the import recipe.
        if (!ProjectAssets.IsImage(key) && !ProjectAssets.IsSkybox(key)) return Generate();
        var cooked = assets.Cook(key);
        var folder = Path.Combine(project.PathOnDisk, "Library", "Previews");
        var path = Path.Combine(folder, Path.GetFileName(cooked) + ".preview.json");
        if (File.Exists(path))
        {
            try
            {
                var preview = JsonSerializer.Deserialize<AssetPreview>(Workspace.Read(path), Workspace.Json);
                if (preview is { Width: > 0 and <= 48, Height: > 0 and <= 48, Pixels: { } pixels }
                    && pixels.Length == preview.Width * preview.Height) return preview;
            }
            catch (Exception error) when (error is JsonException or IOException) { }
        }
        var result = Generate();
        Directory.CreateDirectory(folder);
        Workspace.Write(path, JsonSerializer.Serialize(result, Workspace.Json));
        return result;
    }
}
