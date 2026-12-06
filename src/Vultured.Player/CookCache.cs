using System.Diagnostics;
using System.Security.Cryptography;

namespace Vultured.Player;

internal sealed class CookCache(string directory, Bc7Quality quality = Bc7Quality.Balanced, bool rgba8 = false)
{
    public int Hits { get; private set; }
    public int Misses { get; private set; }
    public double CookMilliseconds { get; private set; }

    public string Get(string recipe, Stream input, Action<Stream, Stream> cook)
    {
        Directory.CreateDirectory(directory);
        var hash = Convert.ToHexString(SHA256.HashData(input));
        input.Position = 0;
        var path = Path.Combine(directory, $"v5-{quality}-{recipe}-{hash}");
        if (File.Exists(path))
        {
            Hits++;
            return path;
        }

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            long start = Stopwatch.GetTimestamp();
            using (var output = File.Create(temp)) cook(input, output);
            CookMilliseconds += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            try { File.Move(temp, path); }
            catch (IOException) when (File.Exists(path)) { }
            Misses++;
            return path;
        }
        finally { File.Delete(temp); }
    }

    public string Asset(BuildAsset asset, ProjectAssets source) =>
        asset.Kind == BuildAssetKind.Raw ? source.TextureFile(asset.Key) : source.Cook(asset.Key, asset.Kind, quality, this, rgba8: rgba8);
}
