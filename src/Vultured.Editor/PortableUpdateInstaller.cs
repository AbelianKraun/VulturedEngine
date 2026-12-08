using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Vultured.Editor;

internal sealed class PortableUpdateInstaller(string currentDirectory, PortableReleases releases)
{
    internal const string Marker = "vultured-portable.version";
    internal const string SetupMarker = "vultured-setup.version";
    internal const string Editor = "Vultured.Editor.exe";
    private const string OpenAl = "soft_oal.dll";
    private const string OpenAlHash = "A6AB25F02BB6ED35BC301655E11DA63C8BF55614A8C51326C7E4F033041A2957";
    private const long MaximumExpandedSize = 1024L * 1024 * 1024;
    internal static Version CurrentVersion
    {
        get
        {
            var version = typeof(PortableUpdateInstaller).Assembly.GetName().Version!;
            return new Version(version.Major, version.Minor, version.Build);
        }
    }

    internal static bool IsSupported => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64 &&
        (VersionMatches(AppContext.BaseDirectory, CurrentVersion) || IsSetup);

    internal static bool IsSetup => VersionMatches(AppContext.BaseDirectory, CurrentVersion, SetupMarker);

    private static bool VersionMatches(string directory, Version version, string name = Marker)
    {
        var marker = new FileInfo(Path.Combine(directory, name));
        return marker.Exists && marker.Length < 64 && File.ReadAllText(marker.FullName).Trim() == version.ToString(3);
    }

    internal async Task Install(PortableRelease release, Func<string, Task> launch, CancellationToken cancellationToken)
    {
        var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(currentDirectory));
        var parent = Directory.GetParent(current)
            ?? throw new InvalidOperationException("Extract the portable editor into its own folder before updating.");
        var target = Path.Combine(parent.FullName, $"Vultured-v{release.Version}-win-x64");
        if (Path.Exists(target)) throw new IOException("The new version folder already exists.");
        var stage = Directory.CreateTempSubdirectory("vultured-update-");
        var pending = Path.Combine(parent.FullName, $".vultured-{Guid.NewGuid():N}");
        var moved = false;
        var installed = false;
        try
        {
            Directory.CreateDirectory(pending);
            var archive = Path.Combine(stage.FullName, "update.zip");
            await releases.Download(release, archive, cancellationToken);
            using (var zip = ZipFile.OpenRead(archive))
            {
                if (zip.Entries.Count > 8192 || zip.Entries.Sum(entry => entry.Length) > MaximumExpandedSize)
                    throw new InvalidDataException("The update package is too large to extract.");
                zip.ExtractToDirectory(pending);
            }
            if (!VersionMatches(pending, release.Version) || !File.Exists(Path.Combine(pending, Editor)) ||
                File.Exists(Path.Combine(pending, OpenAl)))
                throw new InvalidDataException("The archive is not the expected portable editor package.");

            var currentOpenAl = Path.Combine(current, OpenAl);
            if (File.Exists(currentOpenAl))
            {
                var openAl = Path.Combine(pending, OpenAl);
                File.Copy(currentOpenAl, openAl);
                using var library = File.OpenRead(openAl);
                if (Convert.ToHexString(SHA256.HashData(library)) != OpenAlHash)
                    throw new InvalidDataException("Re-run the OpenAL setup on your current editor before updating.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(pending, target);
            moved = true;
            await launch(Path.Combine(target, Editor));
            installed = true;
        }
        finally
        {
            Remove(stage.FullName);
            if (!installed) Remove(moved ? target : pending);
        }
    }

    private static void Remove(string directory)
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static async Task StartEditor(string executable)
    {
        var nonce = Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(PipeName(nonce), PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)! };
        start.ArgumentList.Add("launcher");
        start.ArgumentList.Add("--update-ready");
        start.ArgumentList.Add(nonce);
        using var process = Process.Start(start) ?? throw new IOException("Could not start the new editor.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var ready = pipe.WaitForConnectionAsync(timeout.Token);
            var exited = process.WaitForExitAsync(timeout.Token);
            if (await Task.WhenAny(ready, exited) == exited)
                throw new IOException("The new editor exited before the launcher loaded.");
            await ready;
            var signal = new byte[1];
            await pipe.ReadExactlyAsync(signal, timeout.Token);
            if (signal[0] != 1 || process.HasExited)
                throw new IOException("The new editor did not start.");
        }
        catch
        {
            if (!process.HasExited)
            {
                try { process.Kill(); await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                catch (TimeoutException) { }
            }
            throw;
        }
        finally { timeout.Cancel(); }
    }

    internal static void SignalReady(string nonce)
    {
        if (!Guid.TryParseExact(nonce, "N", out _)) throw new ArgumentException("Invalid launcher handshake.");
        using var pipe = new NamedPipeClientStream(".", PipeName(nonce), PipeDirection.Out, PipeOptions.CurrentUserOnly);
        pipe.Connect(2000);
        pipe.WriteByte(1);
    }

    private static string PipeName(string nonce) => "vultured-portable-" + nonce;
}
