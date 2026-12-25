using Silk.NET.Input;

namespace Vultured.Player;

/// <summary>A session that a game starts with.</summary>
/// <param name="Record">The file to record into.</param>
/// <param name="Replay">The recording to play. The game closes at its end.</param>
/// <param name="TrimAt">Where the rest of <paramref name="Replay"/> becomes a recording of its own, in <paramref name="Record"/>.</param>
internal sealed record PlayerSession(string? Record = null, SessionRecording? Replay = null, double? TrimAt = null);

internal partial class PlayerApp
{
    IInputContext ISessionStage.Devices => Input;
    ISaveStorage ISessionStage.Saves => _saves;
    IReadOnlyList<AppServices> ISessionStage.Scenes => _player.AllServices;
    string? ISessionStage.CaptureState() => _player.CaptureState();

    SessionStart ISessionStage.Describe() => Describe(_player.Loading.Active ?? _startup, [.. _player.Loading.Loaded.Where(name => name != _player.Loading.Active)]);

    private SessionStart Describe(string scene, string[] additive) => new()
    {
        Game = _game, Created = DateTimeOffset.UtcNow, Platform = PlaySession.Platform, Scene = scene, Additive = additive,
        Width = Window.Size.X, Height = Window.Size.Y, Seed = IsDeterministic ? 1 : Random.Shared.Next(), FixedStep = Time.FixedStep,
        PlayerSettings = !IsDeterministic, Language = IsDeterministic ? null : System.Globalization.CultureInfo.CurrentUICulture.Name,
        Quality = _player is null ? null : PlayerOptions.Quality,
    };

    void ISessionStage.Restart(SessionStart start)
    {
        _startupLoad = null;
        Session.EndGame(_player.Dispose);
        EnterSession();
        _player = _createPlayer();
        _player.Start(start);
    }

    /// <summary>A session starts over with the script types that are loaded, and not with a fresh copy whose static fields are new.</summary>
    private protected virtual bool KeepsScripts => false;

    private void BeginLaunch(PlayerSession session)
    {
        if (session.Replay is { } replay)
        {
            if (session.TrimAt is { } at) Session.BeginTrim(replay, at, session.Record);
            else Session.BeginReplay(replay);
            Session.Recorded += _ => Window.Close();
            Session.Ended += _ => Window.Close();
        }
        else if (session.Record is { } file) Session.BeginRecording(Describe(_startup, _additive), file);
        EnterSession();
    }

    private void EndLaunch()
    {
        var recording = Session.State == PlaySessionState.Recording;
        Session.Leave();
        if (recording && _launch?.Record is { } file) Log.Info($"Session file: {Path.GetFullPath(file)}");
    }
}
