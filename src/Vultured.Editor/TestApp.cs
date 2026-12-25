using System.Diagnostics;
using System.Text.Json;
using Vultured.Testing;

namespace Vultured.Editor;

/// <summary>The game while a test runs it: without a window on the screen, sound or the devices and saves of the player.</summary>
internal sealed class TestApp : PlayerApp, IGameTestHost
{
    /// <summary>How long after its limit a test that no longer lets the game run is stopped from outside.</summary>
    private const double StuckSeconds = 5;

    private readonly Workspace _workspace;
    private readonly GameTestSpec _spec;
    private readonly GameTestLoop _loop = new();
    private readonly List<GameTestImage> _images = [];
    private readonly Stopwatch _clock = new();
    private readonly Timer _watchdog;
    private readonly Lock _ending = new();
    private Exception? _scriptFailure;
    private GameTestResult? _result;
    private bool _closing;

    /// <summary>Runs the test in this process and writes its result.</summary>
    public static int RunSpec(Workspace workspace, string file)
    {
        var spec = JsonSerializer.Deserialize<GameTestSpec>(File.ReadAllText(file), Workspace.Json)!;
        TestApp? app = null;
        GameTestResult result;
        try
        {
            using (app = new TestApp(workspace, spec))
            {
                var failed = app.Run() != 0;
                result = app.Result;
                if (failed && result.Passed) result = result with { Outcome = GameTestOutcome.Failed, Message = "Vulkan validation reported errors. See the log." };
            }
        }
        catch (Exception error)
        {
            Log.Error(error.ToString());
            result = app is { Ended: true, Result.Passed: false } ? app.Result
                : Describe(workspace, spec, app is { Started: true } ? GameTestOutcome.Failed : GameTestOutcome.Error, error);
        }
        spec.Write(result);
        return 0;
    }

    public TestApp(Workspace workspace, GameTestSpec spec) : this(workspace, spec, workspace.Settings, new ProjectAssets(workspace.Assets)) { }

    private TestApp(Workspace workspace, GameTestSpec spec, ProjectSettings settings, ProjectAssets assets) : base(assets, spec.Scene, workspace.ListScenes(),
        name => PlayableScene.Load(workspace, assets, name), File.ReadAllBytes(spec.Assembly),
        new ApplicationOptions
        {
            Title = spec.Test.Name, Width = spec.Test.Width, Height = spec.Test.Height, Samples = settings.Window?.Samples ?? new ProjectWindow().Samples,
            Deterministic = true, Visible = false, VSync = false, Validation = spec.Validation, InputScript = "",
        },
        new FileSaveStorage(spec.Saves), layers: settings.Layers, input: settings.Input, actions: workspace.ReadInputMap(settings),
        audio: settings.Audio, playerOptions: settings.StartOptions(), quality: settings.Quality?.Tiers, localization: workspace.ReadLocalization(settings))
    {
        _workspace = workspace;
        _spec = spec;
        _watchdog = new(_ => StopStuck());
    }

    public bool Started => _clock.IsRunning;
    public bool Ended => _result is not null;
    public GameTestResult Result => _result ?? Describe(GameTestOutcome.Failed, "The game quit before the test ended.");

    /// <summary>The test names the types of the game.</summary>
    private protected override bool KeepsScripts => true;

    Scene IGameTestHost.Scene => Scene;
    AppServices IGameTestHost.App => Player.Services;
    ScriptedInput IGameTestHost.Devices => (ScriptedInput)Input;

    protected override void OnBeforeUpdate()
    {
        if (_closing)
        {
            // The frame with the picture of the failure has been drawn.
            Window.Close();
            return;
        }
        base.OnBeforeUpdate();
        if (!Started)
        {
            if (Window.FramebufferSize is var size && (size.X, size.Y) != (_spec.Test.Width, _spec.Test.Height))
                throw new InvalidOperationException($"The test asks for a picture of {_spec.Test.Width} x {_spec.Test.Height} pixels, and this computer gives {size.X} x {size.Y}.");
            _clock.Start();
            _watchdog.Change(TimeSpan.FromSeconds(_spec.Test.TimeLimit + StuckSeconds), Timeout.InfiniteTimeSpan);
            var (test, body) = _spec.Test.Create(Player.Scripts.Defined);
            (test.Host, test.Loop) = (this, _loop);
            _loop.Start(body);
        }
        else _loop.Advance();

        if (_scriptFailure is { } script) End(Describe(_workspace, _spec, GameTestOutcome.Failed, script));
        else if (_loop.Completed) End(_loop.Failure is { } failure ? Describe(_workspace, _spec, GameTestOutcome.Failed, failure) : Describe(GameTestOutcome.Passed, null));
        else if (_clock.Elapsed.TotalSeconds > _spec.Test.TimeLimit) End(Describe(GameTestOutcome.TimedOut, TimeLimitMessage()));
    }

    /// <summary>The game stands still once the test ended, so the picture shows what the test last saw.</summary>
    protected override void OnUpdate()
    {
        if (!_closing) base.OnUpdate();
    }

    protected override void Fail(Exception error) => _scriptFailure ??= error;

    private void End(GameTestResult result)
    {
        lock (_ending)
        {
            _closing = true;
            _result = result with { Frames = (int)_loop.Frame, Seconds = _clock.Elapsed.TotalSeconds, Images = [.. _images] };
            if (result.Passed) return;
            var capture = Path.Combine(_spec.Folder, "failure.png");
            Renderer.RequestScreenshot(Path.Combine(_spec.Output, capture));
            _result = _result with { Capture = capture };
        }
    }

    private string TimeLimitMessage() => FormattableString.Invariant($"The test took longer than its limit of {_spec.Test.TimeLimit} s")
        + (_loop.Waiting is { } what ? $", waiting until {what}." : ".");

    /// <summary>Ends the process when a script or the test never returns: no frame comes that could end it.</summary>
    private void StopStuck()
    {
        lock (_ending)
        {
            if (_closing) return;
            _spec.Write(Describe(GameTestOutcome.TimedOut, FormattableString.Invariant(
                $"The test took longer than its limit of {_spec.Test.TimeLimit} s, and a script never returned to the game.")) with { Seconds = _clock.Elapsed.TotalSeconds });
            Process.GetCurrentProcess().Kill();
        }
    }

    private GameTestResult Describe(GameTestOutcome outcome, string? message) =>
        new(_spec.Test.Name, _spec.Scene, outcome, 0, (int)_loop.Frame, message, [], "", null, []);

    public static GameTestResult Describe(Workspace workspace, GameTestSpec spec, GameTestOutcome outcome, Exception error)
    {
        var cause = error is TestFailedException ? error : error.GetBaseException();
        return new(spec.Test.Name, spec.Scene, outcome, 0, 0, cause is TestFailedException ? cause.Message : $"{cause.GetType().Name}: {cause.Message}",
            [.. PlayProblems.Frames(cause.ToString(), workspace.PathOnDisk).Where(frame => !Path.IsPathRooted(frame.File))], "", null, []);
    }

    async Task IGameTestHost.Load(string name, SceneLoadMode mode) => await Player.Loading.Load(name, mode);

    SessionRecording IGameTestHost.LoadRecording(string file)
    {
        var tests = Path.Combine(_workspace.PathOnDisk, ScriptSources.TestRoot);
        var path = Path.GetFullPath(file, tests);
        if (!File.Exists(path)) throw new TestFailedException($"There is no recording {ScriptSources.TestRoot}/{file}.");
        using var stream = File.OpenRead(path);
        return SessionRecording.Load(stream);
    }

    async Task<string> IGameTestHost.Capture(string file)
    {
        var path = Path.Combine(_spec.Output, _spec.Folder, file);
        Renderer.RequestScreenshot(path);
        await _loop.Frames(1);
        return path;
    }

    async Task IGameTestHost.MatchImage(string name, ImageTolerance tolerance)
    {
        const string references = ScriptSources.TestRoot + "/" + GameTestRunner.ReferenceFolder;
        var file = $"{references}/{name}.png";
        var path = Path.Combine(_workspace.PathOnDisk, file);
        var actual = $"{name}.actual.png";
        var actualPath = await ((IGameTestHost)this).Capture(actual);
        if (_spec.Update)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Move(actualPath, path, overwrite: true);
            _images.Add(new(name, true, Updated: true));
            return;
        }
        var shown = Path.Combine(_spec.Folder, actual);
        if (!File.Exists(path))
        {
            _images.Add(new(name, false, shown));
            throw new TestFailedException($"There is no reference picture {file}. Look at the picture in the results, then run the test with update to keep it.");
        }
        var reference = Path.Combine(_spec.Folder, $"{name}.reference.png");
        var (before, now) = (Picture.Load(path), Picture.Load(actualPath));
        if (before.Width != now.Width || before.Height != now.Height)
        {
            File.Copy(path, Path.Combine(_spec.Output, reference));
            _images.Add(new(name, false, shown, reference));
            throw new TestFailedException($"The picture '{name}' is {now.Width}x{now.Height}, and its reference is {before.Width}x{before.Height}.");
        }
        var result = ImageComparer.Compare(before, now, tolerance.Threshold, out var difference, makeDiff: true);
        double? psnr = double.IsInfinity(result.Psnr) ? null : result.Psnr;
        if (tolerance.Accepts(result))
        {
            File.Delete(actualPath);
            _images.Add(new(name, true, DifferingFraction: result.DifferingFraction, Psnr: psnr));
            return;
        }
        var diff = Path.Combine(_spec.Folder, $"{name}.diff.png");
        File.Copy(path, Path.Combine(_spec.Output, reference));
        PngEncoder.Save(Path.Combine(_spec.Output, diff), difference!.Width, difference.Height, difference.Rgba);
        _images.Add(new(name, false, shown, reference, diff, result.DifferingFraction, psnr));
        throw new TestFailedException(FormattableString.Invariant(
            $"The picture '{name}' differs from {file}: {result.DifferingFraction * 100:0.##} % of its pixels, PSNR {result.Psnr:0.0} dB."));
    }

    protected override void OnUnload()
    {
        _watchdog.Dispose();
        base.OnUnload();
    }
}
