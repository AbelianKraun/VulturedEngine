using Silk.NET.Input;
using Vultured.Player;

namespace Vultured.Web;

public static partial class BrowserPlayer
{
    /// <summary>Frames of a replay that one frame of the page takes on the way to where the viewer wants to start.</summary>
    private const int SkippedFrames = 30;

    private static Func<BrowserSession>? _create;
    private static PlaySession _play = new();
    /// <summary>The pads of the page, for the devices of a game that starts over.</summary>
    private static readonly SortedDictionary<int, (string Name, bool Motors)> _pads = [];

    /// <summary>Starts the game of the page over for a recording or a replay.</summary>
    private sealed class Stage : ISessionStage
    {
        public IInputContext Devices => _session!.Input;
        public ISaveStorage Saves => _session!.SaveFiles;
        public IReadOnlyList<AppServices> Scenes => _session!.AllServices;
        public SessionStart Describe() => _session!.Describe();
        public string? CaptureState() => _session!.CaptureState();

        public void Restart(SessionStart start)
        {
            Begin();
            if (_play.State != PlaySessionState.Replaying) ConnectPads();
        }
    }

    private static void Begin()
    {
        if (_session is { } before) _play.EndGame(before.Dispose);
        _session = null;
        _session = _create!();
    }

    private static void ConnectPads()
    {
        foreach (var (index, pad) in _pads) _session!.Input.ConnectGamepad(index, pad.Name, (low, high) => BrowserSession.Rumble(index, low, high), pad.Motors);
    }

    private static void EndSession()
    {
        if (_session is not null) _play.Leave();
        _play = new();
    }

    private static void RunFrame(double seconds, int width, int height, float scale)
    {
        _play.Prepare();
        var replaying = _play.State == PlaySessionState.Replaying;
        for (var skipped = 0; skipped < SkippedFrames && _play.Skipping; skipped++) _session!.Frame(seconds, width, height, scale, draw: false);
        _session!.Frame(seconds, width, height, scale);
        // The pads of the recording have gone with it.
        if (replaying && _play.State == PlaySessionState.Idle) ConnectPads();
    }
}

internal sealed partial class BrowserSession
{
    private readonly PlaySession _play;
    private readonly PlayerSettings _settings;

    /// <summary>The saves of the player, also while a replay reads those of its recording.</summary>
    internal ISaveStorage SaveFiles { get; }
    internal IReadOnlyList<AppServices> AllServices => [.. _running.OrderBy(item => item.Key != _loading.Active).Select(item => item.Value.App)];
    internal string CaptureState() => _saves.CaptureEverything();

    internal SessionStart Describe() => new()
    {
        Game = _settings.Name, Created = DateTimeOffset.UtcNow, Platform = PlaySession.Platform, Scene = _loading.Active!,
        Additive = [.. _loading.Loaded.Where(name => name != _loading.Active)], Width = (int)_browserWindow.Size.X, Height = (int)_browserWindow.Size.Y, Scale = _guiScale,
        Seed = Random.Shared.Next(), PlayerSettings = true, Language = BrowserLanguage(), Quality = _options.Quality,
    };

    /// <summary>Loads the scenes of a session, with the state it has.</summary>
    private void StartScenes(string scene, IEnumerable<string> additive, string? state)
    {
        Finish(_loading.Load(scene));
        foreach (var name in additive) Finish(_loading.Load(name, SceneLoadMode.Additive));
        if (state is null) return;
        _actions.GoOn();
        Finish(_saves.RestoreEverything(state));

        void Finish(Task request)
        {
            while (!request.IsCompleted && _loading.HasPending) _loading.Update();
            if (request.IsCompleted) request.GetAwaiter().GetResult();
            // The scenes are there. The task hears of it after this turn of the page, which must not wait for it.
            else _ = Report(request);
        }

        static async Task Report(Task request)
        {
            try { await request; }
            catch (Exception error) { Log.Error($"The state of the session could not be restored. {error.Message}"); }
        }
    }
}
