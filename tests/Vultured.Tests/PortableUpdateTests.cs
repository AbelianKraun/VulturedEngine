using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vultured.Editor;

namespace Vultured.Tests;

public sealed class PortableUpdateTests : IDisposable
{
    private const string Archive = "https://github.com/AbelianKraun/VulturedEngine/releases/download/v1.10.0/Vultured-v1.10.0-win-x64.zip";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured-update-test-");

    [Theory]
    [InlineData("1.10.0", "v1.10.0", false)]
    [InlineData("1.11.0", "v1.10.0", false)]
    [InlineData("1.9.9", "v1.10.0-rc.1", true)]
    [InlineData("1.9.9", "v01.10.0", false)]
    public async Task IgnoresEqualOlderAndUnstableReleases(string current, string tag, bool prerelease)
    {
        var source = Source([], tag: tag, prerelease: prerelease);
        Assert.Null(await source.FindUpdate(Version.Parse(current), CancellationToken.None));
    }

    [Fact]
    public async Task InstallsNewerVersionWithItsAudioBesideCurrentAfterVerification()
    {
        var cancellation = CancellationToken.None;
        var current = PrepareCurrent();
        var source = Source(Package());
        var release = Assert.IsType<PortableRelease>(await source.FindUpdate(new Version(1, 9, 9), cancellation));
        string? launched = null;
        await new PortableUpdateInstaller(current + Path.DirectorySeparatorChar, source).Install(release, path =>
        {
            launched = path;
            Assert.Equal("new editor", File.ReadAllText(path));
            Assert.Equal("new audio", File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, "runtimes", "win-x64", "native", "soft_oal.dll")));
            return Task.CompletedTask;
        }, cancellation);
        Assert.Equal(Path.Combine(_root.FullName, "Vultured-v1.10.0-win-x64", PortableUpdateInstaller.Editor), launched);
        Assert.Equal("old editor", File.ReadAllText(Path.Combine(current, PortableUpdateInstaller.Editor)));
    }

    [Fact]
    public async Task ReportsDownloadedBytesAndInstallStepsWhileUpdating()
    {
        var cancellation = CancellationToken.None;
        var current = PrepareCurrent();
        var package = Package();
        var source = Source(package);
        var release = Assert.IsType<PortableRelease>(await source.FindUpdate(new Version(1, 9, 9), cancellation));
        var progress = new UpdateProgress(release.Size);
        await new PortableUpdateInstaller(current, source).Install(release, _ =>
        {
            Assert.Equal(package.Length, progress.Received);
            Assert.Equal(UpdateStep.Starting, progress.Step);
            return Task.CompletedTask;
        }, cancellation, progress);
        Assert.Equal(progress.Total, progress.Received);
    }

    [Fact]
    public async Task CancellingTheDownloadKeepsTheCurrentEditor()
    {
        var current = PrepareCurrent();
        var source = Source(Package());
        var release = Assert.IsType<PortableRelease>(await source.FindUpdate(new Version(1, 9, 9), CancellationToken.None));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new PortableUpdateInstaller(current, source).Install(release, _ => Task.CompletedTask, cancel.Token, new UpdateProgress(release.Size)));
        Assert.Equal("old editor", File.ReadAllText(Path.Combine(current, PortableUpdateInstaller.Editor)));
        Assert.False(Directory.Exists(Path.Combine(_root.FullName, "Vultured-v1.10.0-win-x64")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeepsCurrentEditorIfHashOrStartupFails(bool badHash)
    {
        var cancellation = CancellationToken.None;
        var current = PrepareCurrent();
        var source = Source(Package(), digest: badHash ? new string('0', 64) : null);
        var release = Assert.IsType<PortableRelease>(await source.FindUpdate(new Version(1, 9, 9), cancellation));
        var started = false;
        var task = new PortableUpdateInstaller(current, source).Install(release, _ =>
        {
            started = true;
            throw new IOException("Startup failed.");
        }, cancellation);
        if (badHash) await Assert.ThrowsAsync<InvalidDataException>(() => task);
        else await Assert.ThrowsAsync<IOException>(() => task);
        Assert.Equal(!badHash, started);
        Assert.Equal([current], Directory.GetDirectories(_root.FullName));
        Assert.Equal("old editor", File.ReadAllText(Path.Combine(current, PortableUpdateInstaller.Editor)));
    }

    [Fact]
    public async Task RejectsUnexpectedAssetLocation()
    {
        var source = Source(Package(), archive: Archive.Replace("github.com", "example.com"));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            source.FindUpdate(new Version(1, 9, 9), CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetupUpdatesUseOnlyTheNamedInstallerAndVerifyItsHash(bool badHash)
    {
        const string name = "Vultured-v1.10.0-win-x64-setup.exe";
        const string address = "https://github.com/AbelianKraun/VulturedEngine/releases/download/v1.10.0/" + name;
        var bytes = Encoding.ASCII.GetBytes("installer fixture");
        var source = Source(bytes, digest: badHash ? new string('0', 64) : null, archive: address, name: name);
        var current = new Version(1, 9, 9);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.FindUpdate(current, CancellationToken.None));
        var release = Assert.IsType<PortableRelease>(await source.FindUpdate(current, CancellationToken.None, setup: true));
        var destination = Path.Combine(_root.FullName, name);
        if (badHash)
            await Assert.ThrowsAsync<InvalidDataException>(() => source.Download(release, destination, CancellationToken.None));
        else
        {
            await source.Download(release, destination, CancellationToken.None);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(destination));
        }
    }

    [Theory]
    [InlineData("release-assets.githubusercontent.com", true)]
    [InlineData("release-assets.githubusercontent.com.example.com", false)]
    public async Task OnlyDownloadsFromTheApprovedGitHubAssetHost(string host, bool allowed)
    {
        var bytes = Package();
        var source = Source(bytes, redirect: new Uri($"https://{host}/asset"));
        var release = Assert.IsType<PortableRelease>(await source.FindUpdate(new Version(1, 9, 9), CancellationToken.None));
        var destination = Path.Combine(_root.FullName, "asset.zip");
        var download = source.Download(release, destination, CancellationToken.None);
        if (allowed)
        {
            await download;
            Assert.Equal(bytes, await File.ReadAllBytesAsync(destination));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => download);
            Assert.False(File.Exists(destination));
        }
    }

    private string PrepareCurrent()
    {
        var current = Directory.CreateDirectory(Path.Combine(_root.FullName, "current")).FullName;
        File.WriteAllText(Path.Combine(current, PortableUpdateInstaller.Editor), "old editor");
        File.WriteAllText(Path.Combine(current, "soft_oal.dll"), "old audio");
        return current;
    }

    private static byte[] Package()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(PortableUpdateInstaller.Marker, "1.10.0");
            Add(PortableUpdateInstaller.Editor, "new editor");
            Add("runtimes/win-x64/native/soft_oal.dll", "new audio");
            void Add(string name, string content)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
                writer.Write(content);
            }
        }
        return buffer.ToArray();
    }

    private static PortableReleases Source(byte[] bytes, string? digest = null, string tag = "v1.10.0",
        bool prerelease = false, string archive = Archive, Uri? redirect = null, string name = "Vultured-v1.10.0-win-x64.zip")
    {
        var metadata = JsonSerializer.Serialize(new
        {
            tag_name = tag, draft = false, prerelease,
            assets = new[] { new
            {
                name, browser_download_url = archive,
                state = "uploaded", size = bytes.Length, digest = "sha256:" + (digest ?? Convert.ToHexString(SHA256.HashData(bytes))),
            } },
        });
        return new PortableReleases(new HttpClient(new FixtureHttp(request =>
        {
            Assert.Null(request.Headers.Authorization);
            var uri = request.RequestUri!.AbsoluteUri;
            if (uri == "https://api.github.com/repos/AbelianKraun/VulturedEngine/releases/latest")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(metadata) };
            if (uri == archive && redirect is not null)
                return new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = redirect } };
            if (uri == archive || uri == redirect?.AbsoluteUri)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            throw new InvalidOperationException("Unexpected request.");
        })));
    }

    [Fact]
    public void A_failed_update_says_why()
    {
        var failed = Task.FromException(new IOException("The new version folder already exists.\nMore."));
        Assert.Equal("Update failed: The new version folder already exists.", PortableUpdatePanel.Failure("Update failed", failed));
        Assert.Equal("Update failed: It took too long.", PortableUpdatePanel.Failure("Update failed", Task.FromCanceled(new CancellationToken(true))));
    }

    public void Dispose() => _root.Delete(recursive: true);

    private sealed class FixtureHttp(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
