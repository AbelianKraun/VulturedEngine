using System.Diagnostics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed class PortableUpdatePanel
{
    private readonly PortableReleases _releases = PortableReleases.Create();
    private readonly bool _setup = PortableUpdateInstaller.IsSetup;
    private Task<PortableRelease?>? _check;
    private PortableRelease? _candidate;
    private Task? _install;
    private Task<string>? _download;
    private string? _downloadDirectory;
    private string? _status;
    internal bool Installing => _install is not null;

    // Returns true only after the replacement launcher is ready.
    internal bool Draw()
    {
        if (_check is { IsCompleted: true })
        {
            if (_check.IsCompletedSuccessfully)
            {
                _candidate = _check.Result;
                _status = _candidate is { } update ? $"Vultured {update.Version} is available." : "You have the latest stable version.";
            }
            else _status = "Could not check for a stable update.";
            _ = _check.Exception;
            _check = null;
        }
        if (_install is { IsCompleted: true })
        {
            if (_install.IsCompletedSuccessfully) return true;
            _ = _install.Exception;
            _status = "Update failed. The current editor is still available.";
            _install = null;
        }
        if (_download is { IsCompleted: true })
        {
            if (_download.IsCompletedSuccessfully)
            {
                _downloadDirectory = _download.Result;
                _status = "Setup verified. Close Vultured before running it to install the update.";
            }
            else
            {
                _ = _download.Exception;
                _status = "Could not download and verify Setup. The current editor is still available.";
            }
            _download = null;
        }

        ImGui.TextDisabled($"{(_setup ? "Installed" : "Portable")} editor {PortableUpdateInstaller.CurrentVersion}");
        ImGui.SameLine();
        ImGui.BeginDisabled(_check is not null || Installing || _download is not null);
        if (EditorWidgets.Toolbar(EditorIcon.RotateCw, "Check for updates"))
        {
            _candidate = null;
            _downloadDirectory = null;
            _status = "Checking GitHub Releases…";
            _check = Check();
        }
        if (_candidate is { } candidate)
        {
            ImGui.SameLine();
            var label = _setup ? $"Download Setup {candidate.Version}" : $"Install and open {candidate.Version}";
            if (EditorWidgets.Toolbar(EditorIcon.Download, label, EditorTone.Primary))
            {
                if (_setup)
                {
                    _status = "Downloading and verifying Setup…";
                    _download = DownloadSetup(candidate);
                }
                else
                {
                    _status = "Verifying and preparing the new editor…";
                    _install = Task.Run(() => Install(candidate));
                }
            }
        }
        ImGui.EndDisabled();
        if (_downloadDirectory is { } directory && EditorWidgets.Toolbar(EditorIcon.Folder, "Open Setup download folder"))
        {
            try { Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _status = $"Open this folder to run the verified Setup: {directory}";
            }
        }
        if (_status is { } status) ImGui.TextWrapped(status);
        return false;
    }

    private async Task<PortableRelease?> Check()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        return await _releases.FindUpdate(PortableUpdateInstaller.CurrentVersion, timeout.Token, _setup);
    }

    private async Task<string> DownloadSetup(PortableRelease release)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var directory = Directory.CreateTempSubdirectory("vultured-setup-download-");
        try
        {
            var name = $"Vultured-v{release.Version}-win-x64-setup.exe";
            await _releases.Download(release, Path.Combine(directory.FullName, name), timeout.Token);
            return directory.FullName;
        }
        catch
        {
            try { directory.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private async Task Install(PortableRelease release)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var installer = new PortableUpdateInstaller(AppContext.BaseDirectory, _releases);
        await installer.Install(release, PortableUpdateInstaller.StartEditor, timeout.Token);
    }
}
