using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vultured.Editor;

internal sealed record PortableRelease(Version Version, Uri Archive, long Size, string Digest);

internal enum UpdateStep { Downloading, Extracting, Starting }

/// <summary>How far an update has got. The download thread writes it; the editor reads it every frame.</summary>
internal sealed class UpdateProgress(long total)
{
    private long _received;
    private volatile UpdateStep _step;
    internal long Total { get; } = total;
    internal long Received => Interlocked.Read(ref _received);
    internal UpdateStep Step { get => _step; set => _step = value; }
    internal void Add(long bytes) => Interlocked.Add(ref _received, bytes);
}

internal sealed partial class PortableReleases(HttpClient http)
{
    private const string Repository = "AbelianKraun/VulturedEngine";
    private const long MaximumArchiveSize = 512 * 1024 * 1024;
    private static readonly Uri Latest = new($"https://api.github.com/repos/{Repository}/releases/latest");
    private static readonly HttpClient GitHub = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseDefaultCredentials = false,
    })
    {
        MaxResponseContentBufferSize = 1024 * 1024,
    };

    [GeneratedRegex(@"\Av(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex StableTag();

    internal static PortableReleases Create() => new(GitHub);

    internal async Task<PortableRelease?> FindUpdate(Version current, CancellationToken cancellationToken, bool setup = false)
    {
        using var request = Request(Latest);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("Stable releases are unavailable.");
        response.EnsureSuccessStatusCode();
        await using var metadata = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var json = await JsonDocument.ParseAsync(metadata, cancellationToken: cancellationToken);
        var release = json.RootElement;
        var tag = release.GetProperty("tag_name").GetString();
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            tag is null || !StableTag().IsMatch(tag) || !Version.TryParse(tag[1..], out var version) || version <= current)
            return null;

        var suffix = setup ? "-setup.exe" : ".zip";
        var name = $"Vultured-{tag}-win-x64{suffix}";
        var archive = new Uri($"https://github.com/{Repository}/releases/download/{tag}/{name}");
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != name) continue;
            var size = asset.GetProperty("size").GetInt64();
            var digest = asset.GetProperty("digest").GetString();
            if (asset.GetProperty("browser_download_url").GetString() != archive.AbsoluteUri ||
                asset.GetProperty("state").GetString() != "uploaded" || size is <= 0 or > MaximumArchiveSize ||
                digest is null || digest.Length != 71 || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                !digest.AsSpan(7).ContainsOnlyHex())
                throw new InvalidDataException("The update asset does not have valid GitHub metadata.");
            return new PortableRelease(version, archive, size, digest[7..]);
        }
        throw new InvalidOperationException($"This release has no Windows x64 {(setup ? "Setup" : "portable")} update.");
    }

    internal async Task Download(PortableRelease release, string destination, CancellationToken cancellationToken,
        UpdateProgress? progress = null)
    {
        using var first = Request(release.Archive);
        using var response = await http.SendAsync(first, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect)
        {
            var redirect = response.Headers.Location;
            if (redirect is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 } ||
                redirect.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException("GitHub redirected the update to an unexpected host.");
            using var next = Request(redirect);
            using var asset = await http.SendAsync(next, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            await SaveVerified(asset);
        }
        else await SaveVerified(response);

        async Task SaveVerified(HttpResponseMessage asset)
        {
            asset.EnsureSuccessStatusCode();
            await using var input = await asset.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            long total = 0;
            int length;
            while ((length = await input.ReadAsync(buffer, cancellationToken)) > 0)
            {
                total += length;
                if (total > release.Size) throw new InvalidDataException("The update archive exceeds its advertised size.");
                hash.AppendData(buffer.AsSpan(0, length));
                await output.WriteAsync(buffer.AsMemory(0, length), cancellationToken);
                progress?.Add(length);
            }
            if (total != release.Size || !hash.GetHashAndReset().AsSpan().SequenceEqual(Convert.FromHexString(release.Digest)))
                throw new InvalidDataException("The update archive failed SHA-256 verification.");
        }
    }

    private static HttpRequestMessage Request(Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("VulturedEditor-PortableUpdater/1.0");
        return request;
    }
}

file static class HexCharacters
{
    internal static bool ContainsOnlyHex(this ReadOnlySpan<char> text)
    {
        foreach (var character in text)
            if (!char.IsAsciiHexDigit(character)) return false;
        return true;
    }
}
