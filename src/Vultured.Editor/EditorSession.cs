using System.Numerics;
using ImGuiNET;
using Silk.NET.Input;
using Vultured.Player;

namespace Vultured.Editor;

// The game in Play as a session: recorded with its input, and started over to replay one.
internal sealed partial class EditorApp : ISessionStage
{
    /// <summary>The game that Play runs, and how to start it over.</summary>
    private sealed record PlayedGame(string Name, ISaveStorage Saves, Func<ScenePlayer> Create);

    private PlayedGame? _playedGame;
    /// <summary>Records every Play from its start.</summary>
    private bool _recordPlay;
    /// <summary>What the next Play replays, from its start and from where it is shown.</summary>
    private (SessionRecording Recording, double At)? _nextReplay;
    /// <summary>The replay pauses here, for whoever wanted to see this moment.</summary>
    private double? _pauseAt;

    /// <summary>A file for the first recording of this run, given on the command line.</summary>
    public string? SessionFile { init => _recordPlay = (_sessionFile = value) is not null; }
    private string? _sessionFile;

    internal override bool SessionFollowsFrames => false;

    /// <summary>The picture of the game in pixels. A session has its own size, whatever the panel does.</summary>
    private Vector2 GameSize => Session.Tape is { } tape ? new Vector2(tape.Width, tape.Height) * Canvas.Scale : new(_gameTexture.Width, _gameTexture.Height);

    IInputContext ISessionStage.Devices => _playInput!;
    ISaveStorage ISessionStage.Saves => _playedGame!.Saves;
    IReadOnlyList<AppServices> ISessionStage.Scenes => _play!.AllServices;
    string? ISessionStage.CaptureState() => _play!.CaptureState();

    SessionStart ISessionStage.Describe()
    {
        var active = _play?.Loading.Active ?? _sceneName;
        var (width, height) = GamePanel();
        return new()
        {
            Game = _playedGame!.Name, Created = DateTimeOffset.UtcNow, Platform = PlaySession.Platform, Scene = active,
            Additive = [.. _play?.Loading.Loaded.Where(name => name != active) ?? AdditiveSceneFiles().Select(file => file.Name)],
            Width = width, Height = height, Seed = IsDeterministic ? 1 : Random.Shared.Next(), FixedStep = Time.FixedStep, PlayerSettings = !IsDeterministic,
            Language = _previewLanguage ?? (IsDeterministic ? null : System.Globalization.CultureInfo.CurrentUICulture.Name),
            Quality = PlayerOptions.Quality,
        };
    }

    void ISessionStage.Restart(SessionStart start)
    {
        CommitTransformDrag();
        var before = _play!;
        _play = null;
        Session.EndGame(before.Dispose);
        EnterSession();
        _playClock = new PlayClock(start.FixedStep);
        _play = _playedGame!.Create();
        _play.Start(start);
        ShowRunningScene();
    }

    private (int Width, int Height) GamePanel() =>
        (Math.Max(1, (int)MathF.Round(_gameTexture.Width / Canvas.Scale)), Math.Max(1, (int)MathF.Round(_gameTexture.Height / Canvas.Scale)));

    /// <summary>Before the game of Play exists.</summary>
    private void BeginPlaySession(PlayedGame game)
    {
        _playedGame = game;
        Session.Stage = this;
        Session.Recorded += SessionRecorded;
        if (_nextReplay is { } next)
        {
            _nextReplay = null;
            Session.BeginReplay(next.Recording, next.At);
            _pauseAt = next.At > 0 ? next.At : null;
            _playClock = new PlayClock(next.Recording.Start.FixedStep);
        }
        else if (_recordPlay) Session.BeginRecording(((ISessionStage)this).Describe(), TakeSessionFile() ?? SessionFiles.New(_project, _sceneName));
        EnterSession();
    }

    /// <summary>The file of <c>--record</c>, which holds the first Play and not the last.</summary>
    private string? TakeSessionFile()
    {
        var file = _sessionFile;
        _sessionFile = null;
        return file;
    }

    /// <summary>Before the game of Play goes.</summary>
    private void EndSession()
    {
        if (_playedGame is null) return;
        LeaveSession();
        Session.Recorded -= SessionRecorded;
        Session.Stage = null;
        (_playedGame, _pauseAt) = (null, null);
    }

    private void SessionRecorded(SessionRecording recording)
    {
        _sessionFiles = null;
        Report(FormattableString.Invariant($"Recorded a session of {recording.Duration:0.0} s. It is in View, Sessions."));
    }

    /// <summary>Moves the clock of Play on by a frame, with the session around it. False while the game stands still.</summary>
    private bool AdvancePlay()
    {
        if (_play is null || _playClock is not { } clock) return false;
        if (clock.Running)
        {
            try { Session.Prepare(); }
            catch (Exception error)
            {
                _playProblems.Fail(error);
                StopPlay();
                ReportFailure(error);
                return false;
            }
            clock = _playClock;
        }
        if (Session.State == PlaySessionState.Replaying && _pauseAt is { } at && Session.Seconds >= at)
        {
            _pauseAt = null;
            if (!clock.Paused) clock.TogglePause();
        }
        if (!clock.Running)
        {
            Session.Pause();
            return false;
        }
        var replaying = Session.State == PlaySessionState.Replaying;
        var (width, height) = GamePanel();
        if (Session.State == PlaySessionState.Idle)
        {
            AdvanceSession(Time.Delta, width, height);
            // Also after a session that a script or the panel ended early.
            clock.Time.FixedStep = Time.FixedStep;
            return clock.Advance(Time.Delta);
        }
        if (clock.Advance(Time.Delta, seconds => AdvanceSession(seconds, width, height))) return true;
        if (replaying && Session.Result is { } result)
        {
            // From here on the game is the player's again.
            clock.Time.FixedStep = Time.FixedStep;
            Report(result.Matches ? "The replay did the same as the recording. The game is paused at its end; Resume plays on." : $"The replay went another way from {result.Divergence}.", error: !result.Matches);
        }
        return false;
    }

    /// <summary>Starts Play with a recording, or the game that runs over.</summary>
    private void ReplaySession(SessionRecording recording, double at = 0)
    {
        if (_play is null)
        {
            _nextReplay = (recording, at);
            RunCommand(EditorCommand.PlayStop);
            return;
        }
        Session.Replay(recording, at);
        _pauseAt = at > 0 ? at : null;
        if (_playClock is { Paused: true } clock) clock.TogglePause();
    }

    private void DrawSessionButton()
    {
        var state = Session.State;
        var on = state != PlaySessionState.Idle || _play is null && _recordPlay;
        if (on) ImGui.PushStyleColor(ImGuiCol.Text, state == PlaySessionState.Replaying ? Accent : Error);
        var tooltip = state switch
        {
            PlaySessionState.Recording => FormattableString.Invariant($"Stop recording the session ({Session.Seconds:0} s)"),
            PlaySessionState.Replaying => "Stop the replay and play on",
            _ when _play is not null => "Record the session from this moment, to replay it exactly",
            _ => on ? "Do not record the next Play" : "Record the session of the next Play from its start, to replay it exactly",
        };
        if (EditorWidgets.IconButton(EditorIcon.Film, tooltip, _job is null))
        {
            if (state != PlaySessionState.Idle) Session.Stop();
            else if (_play is null) _recordPlay = !_recordPlay;
            else
            {
                Session.Record(new() { File = SessionFiles.New(_project, _play.Loading.Active ?? _sceneName) });
                if (_playClock is { Paused: true } clock) clock.TogglePause();
            }
        }
        if (on) ImGui.PopStyleColor();
    }
}
