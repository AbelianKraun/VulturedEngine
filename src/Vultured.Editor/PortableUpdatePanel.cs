using ImGuiNET;

namespace Vultured.Editor;

internal sealed class PortableUpdatePanel
{
    private readonly PortableReleases _releases = PortableReleases.Create();
    private Task<PortableRelease?>? _check;
    private PortableRelease? _candidate;
    private Task? _install;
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

        ImGui.TextDisabled($"Portable editor {PortableUpdateInstaller.CurrentVersion}");
        ImGui.SameLine();
        ImGui.BeginDisabled(_check is not null || Installing);
        if (EditorWidgets.Toolbar(EditorIcon.RotateCw, "Check for updates"))
        {
            _candidate = null;
            _status = "Checking GitHub Releases…";
            _check = Check();
        }
        if (_candidate is { } candidate)
        {
            ImGui.SameLine();
            if (EditorWidgets.Toolbar(EditorIcon.Download, $"Install and open {candidate.Version}", EditorTone.Primary))
            {
                _status = "Verifying and preparing the new editor…";
                _install = Task.Run(() => Install(candidate));
            }
        }
        ImGui.EndDisabled();
        if (_status is { } status) ImGui.TextWrapped(status);
        return false;
    }

    private async Task<PortableRelease?> Check()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        return await _releases.FindUpdate(PortableUpdateInstaller.CurrentVersion, timeout.Token);
    }

    private async Task Install(PortableRelease release)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var installer = new PortableUpdateInstaller(AppContext.BaseDirectory, _releases);
        await installer.Install(release, PortableUpdateInstaller.StartEditor, timeout.Token);
    }
}
