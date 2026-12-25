using System.Diagnostics;
using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed class PortableUpdatePanel
{
    private readonly PortableReleases _releases = PortableReleases.Create();
    private readonly bool _setup = PortableUpdateInstaller.IsSetup;
    private Task<PortableRelease?>? _check;
    // The check the launcher starts by itself: it speaks only when it finds an update.
    private bool _quietCheck = true;
    private PortableRelease? _candidate;
    private Task? _install;
    private Task<string>? _download;
    private string? _downloadDirectory;
    private string? _status;
    // The running download or install: what it reports, its clock and the user's Cancel.
    private UpdateProgress? _progress;
    private readonly Stopwatch _elapsed = new();
    private CancellationTokenSource? _cancel;
    private bool _cancelled;
    internal bool Installing => _install is not null;
    private bool Busy => _install is not null || _download is not null;

    // Returns true only after the replacement launcher is ready.
    internal bool Draw()
    {
        if (_quietCheck && _check is null && _candidate is null) _check = Check();
        if (_check is { IsCompleted: true })
        {
            if (_check.IsCompletedSuccessfully)
            {
                _candidate = _check.Result;
                _status = _candidate is { } update ? $"Vultured {update.Version} is available." :
                    _quietCheck ? null : "You have the latest stable version.";
            }
            else
            {
                var failure = Failure("Could not check for a stable update", _check);
                _status = _quietCheck ? null : failure;
            }
            _check = null;
            _quietCheck = false;
        }
        if (_install is { IsCompleted: true })
        {
            if (_install.IsCompletedSuccessfully) return true;
            var failure = Failure("Update failed", _install);
            _status = Cancelled ? "Update cancelled. The current editor is still available." : failure;
            _install = null;
            Finish();
        }
        if (_download is { IsCompleted: true })
        {
            if (_download.IsCompletedSuccessfully)
            {
                // Hand over to the verified Setup and close, so it can replace this installation.
                var setup = _download.Result;
                try
                {
                    var start = new ProcessStartInfo(setup) { WorkingDirectory = Path.GetDirectoryName(setup)! };
                    start.ArgumentList.Add("/update");
                    Process.Start(start)?.Dispose();
                    return true;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    _downloadDirectory = Path.GetDirectoryName(setup);
                    _status = "Setup is verified but could not start. Close Vultured and run it from its folder.";
                }
            }
            else
            {
                var failure = Failure("Could not download and verify Setup", _download);
                _status = Cancelled ? "Download cancelled." : failure;
            }
            _download = null;
            Finish();
        }

        DrawStatusBar();
        return false;
    }

    /// <summary>Vertical padding of the status bar around its one row.</summary>
    internal static float Padding => 8 * EditorStyle.Scale;

    /// <summary>Height of the status bar the launcher fixes along the bottom of its window.</summary>
    internal static float Height => (float)EditorDensity.Compact * EditorStyle.Scale + 2 * Padding;

    // One row at the bottom of the launcher: the version and the update status, or the progress while an update runs, on
    // the left; the actions on the right.
    private void DrawStatusBar()
    {
        var start = ImGui.GetCursorPosX();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var rowHeight = (float)EditorDensity.Compact * EditorStyle.Scale;
        var right = start + ImGui.GetContentRegionAvail().X;
        var cancellable = Busy && _progress?.Step != UpdateStep.Starting;
        var install = _candidate is { } offered && !Busy
            ? _setup ? $"Install {offered.Version}" : $"Install and open {offered.Version}"
            : null;
        var actions = Busy
            ? cancellable ? EditorWidgets.ToolbarWidth(EditorIcon.CircleX, "Cancel") : 0
            : rowHeight + (install is null ? 0 : spacing + EditorWidgets.ToolbarWidth(EditorIcon.Download, install)) +
              (_downloadDirectory is null ? 0 : spacing + EditorWidgets.ToolbarWidth(EditorIcon.Folder, "Open Setup folder"));

        if (Busy && _progress is { } running && _candidate is { } target)
        {
            var (fraction, label) = Progress(running, target);
            ImGui.ProgressBar(fraction, new Vector2(MathF.Max(1, right - start - actions - (actions > 0 ? spacing : 0)), rowHeight), label);
        }
        else
        {
            ImGui.AlignTextToFramePadding();
            EditorWidgets.DisabledText($"{(_setup ? "Installed" : "Portable")} editor {PortableUpdateInstaller.CurrentVersion}");
            if (_check is not null || _status is not null)
            {
                ImGui.SameLine();
                ImGui.TextDisabled("·");
                ImGui.SameLine();
                var text = _check is not null && !_quietCheck ? "Checking GitHub Releases…" : _status ?? "";
                DrawStatusText(text, right - actions - (actions > 0 ? spacing : 0) - ImGui.GetCursorPosX());
            }
        }
        if (actions <= 0) return;

        ImGui.SameLine(right - actions);
        if (Busy)
        {
            ImGui.BeginDisabled(_cancelled);
            if (EditorWidgets.Toolbar(EditorIcon.CircleX, "Cancel"))
            {
                _cancelled = true;
                _cancel?.Cancel();
            }
            ImGui.EndDisabled();
            return;
        }
        if (EditorWidgets.IconButton(EditorIcon.RotateCw, "Check for updates", enabled: _check is null))
        {
            _candidate = null;
            _downloadDirectory = null;
            _status = null;
            _check = Check();
        }
        if (_downloadDirectory is { } directory)
        {
            ImGui.SameLine();
            if (EditorWidgets.Toolbar(EditorIcon.Folder, "Open Setup folder"))
            {
                try { Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true })?.Dispose(); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    _status = $"Open this folder to run the verified Setup: {directory}";
                }
            }
        }
        if (install is not null && _candidate is { } candidate)
        {
            ImGui.SameLine();
            if (EditorWidgets.Toolbar(EditorIcon.Download, install, EditorTone.Primary)) Start(candidate);
        }
    }

    /// <summary>The status in one row of <paramref name="width"/>. One that is longer ends in an ellipsis and shows whole as a tooltip.</summary>
    private void DrawStatusText(string text, float width)
    {
        var shown = text;
        while (shown.Length > 1 && ImGui.CalcTextSize(shown).X > width) shown = shown.TrimEnd('…')[..^1] + "…";
        if (_candidate is not null) EditorWidgets.ColoredText(EditorPalette.Green, shown);
        else EditorWidgets.DisabledText(shown);
        if (shown != text && ImGui.IsItemHovered()) EditorWidgets.SetTooltip(text);
    }

    /// <summary>Logs why <paramref name="task"/> did not succeed, and returns it as a status of one line.</summary>
    internal static string Failure(string what, Task task)
    {
        var cause = task.Exception?.GetBaseException();
        Log.Warning($"{what}: {cause?.ToString() ?? "It was cancelled or took too long."}");
        return $"{what}: {cause?.Message.Split('\n')[0].Trim() ?? "It took too long."}";
    }

    private void Start(PortableRelease candidate)
    {
        _status = null;
        _downloadDirectory = null;
        _progress = new UpdateProgress(candidate.Size);
        _cancel = new CancellationTokenSource(TimeSpan.FromMinutes(30));
        _cancelled = false;
        _elapsed.Restart();
        var progress = _progress;
        var token = _cancel.Token;
        if (_setup) _download = DownloadSetup(candidate, progress, token);
        else _install = Task.Run(() => Install(candidate, progress, token));
    }

    private bool Cancelled => _cancelled;

    private void Finish()
    {
        _elapsed.Stop();
        _cancel?.Dispose();
        _cancel = null;
        _progress = null;
    }

    private (float Fraction, string Label) Progress(UpdateProgress progress, PortableRelease release)
    {
        var received = progress.Received;
        var what = _setup ? "Setup" : "editor";
        switch (progress.Step)
        {
            case UpdateStep.Downloading:
                var fraction = progress.Total > 0 ? Math.Clamp((float)received / progress.Total, 0, 1) : 0;
                var label = $"Downloading {what} {release.Version} · {Megabytes(received)} / {Megabytes(progress.Total)} MB";
                var seconds = _elapsed.Elapsed.TotalSeconds;
                if (_cancelled) return (fraction, "Cancelling…");
                if (seconds < 1 || received <= 0) return (fraction, label);
                var rate = received / seconds;
                var left = TimeSpan.FromSeconds(Math.Ceiling((progress.Total - received) / rate));
                return (fraction, $"{label} · {Megabytes((long)rate)} MB/s · {Remaining(left)} left");
            case UpdateStep.Extracting:
                return (1, _cancelled ? "Cancelling…" : $"Verified. Extracting Vultured {release.Version}…");
            default:
                return (1, _setup ? $"Starting Setup {release.Version}…" : $"Starting Vultured {release.Version}…");
        }
    }

    private static string Megabytes(long bytes) => (bytes / (1024d * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    private static string Remaining(TimeSpan left) =>
        left.TotalMinutes >= 1 ? $"{(int)left.TotalMinutes} min {left.Seconds} s" : $"{Math.Max(1, left.Seconds)} s";

    private async Task<PortableRelease?> Check()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        return await _releases.FindUpdate(PortableUpdateInstaller.CurrentVersion, timeout.Token, _setup);
    }

    private async Task<string> DownloadSetup(PortableRelease release, UpdateProgress progress, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("vultured-setup-download-");
        try
        {
            var name = $"Vultured-v{release.Version}-win-x64-setup.exe";
            var setup = Path.Combine(directory.FullName, name);
            await _releases.Download(release, setup, cancellationToken, progress);
            progress.Step = UpdateStep.Starting;
            return setup;
        }
        catch
        {
            try { directory.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private Task Install(PortableRelease release, UpdateProgress progress, CancellationToken cancellationToken) =>
        new PortableUpdateInstaller(AppContext.BaseDirectory, _releases)
            .Install(release, PortableUpdateInstaller.StartEditor, cancellationToken, progress);
}
