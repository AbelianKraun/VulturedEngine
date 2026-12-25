using System.Numerics;
using Silk.NET.Core;
using Silk.NET.Input;

namespace Vultured.Player;

internal partial class PlayerApp : Application, ISessionStage
{
    private readonly Func<ScenePlayer> _createPlayer;
    private readonly ISaveStorage _saves;
    private readonly string _game;
    private readonly PlayerSession? _launch;
    private ScenePlayer _player;
    private readonly string _startup;
    private readonly string[] _additive;
    private Texture? _splash;
    private Task? _startupLoad;
    private Exception? _failure;

    public PlayerApp(ProjectAssets assets, string startup, string[] names, Func<string, Scene> read,
        byte[]? assembly, ApplicationOptions options, ISaveStorage saves, string? icon = null, ProjectLayers? layers = null,
        string[]? additive = null, string? splash = null, Dictionary<string, Key>? input = null, InputActionMap? actions = null,
        ProjectWindow? window = null, AudioMixerSettings? audio = null, PlayerOptionSettings? playerOptions = null, IReadOnlyList<QualityTier>? quality = null,
        LocalizationSettings? localization = null, PlayerSession? session = null) : base(options with { DebugOverlay = false })
    {
        _startup = startup;
        _additive = additive ?? [];
        (_saves, _game, _launch) = (saves, options.Title, session);
        _createPlayer = () => new ScenePlayer(this, assets, names, read, assembly, scene => Scene = scene, saves, layers, input, actions, window, audio, playerOptions, quality, localization, KeepsScripts ? _player?.Scripts : null);
        Session.Stage = this;
        if (session is not null) BeginLaunch(session);
        _player = _createPlayer();
        Own(new Running(this));
        // Before the scripts start, so they already see the size they will draw at. An automated run or a requested size
        // keeps the window it opened with, the same on every machine.
        if (window is not null)
        {
            WindowBackend.Request = _player.Window.Saved;
            FlushWindow();
            _player.Window.Settle();
        }
        if (icon is not null && !OperatingSystem.IsMacOS())
        {
            using var stream = assets.OpenPixels(icon);
            var image = CookedTexture.ReadImage(stream);
            Window.SetWindowIcon([new RawImage(image.Width, image.Height, image.Data)]);
        }
        if (splash is not null)
        {
            using var stream = assets.OpenPixels(splash);
            var image = CookedTexture.ReadImage(stream);
            _splash = new Texture(Device, image.Width, image.Height, image.Data, srgb: true, name: "Player startup splash");
        }
        ShowStats = false;
    }

    /// <summary>Ends whichever game runs last.</summary>
    private sealed class Running(PlayerApp app) : IDisposable
    {
        public void Dispose() => app._player.Dispose();
    }

    internal ScenePlayer Player => _player;

    protected override IReadOnlyList<Scene> AdditiveScenes => _player.Additive;
    internal override float? SimulationDelta => _startupLoad is null && !_player.Sharpening ? base.SimulationDelta : null;

    internal override bool HoldsQuality => _startupLoad is not null || _player.Loading.HasPending || _player.Sharpening;

    protected override void OnLoad()
    {
        if (Session.Tape is { } tape)
        {
            _splash?.Dispose();
            _splash = null;
            _player.Start(tape.Start);
            return;
        }
        if (_splash is null)
        {
            _player.Start(_startup, _additive);
            return;
        }
        var requests = new List<Task> { _player.Loading.LoadAsync(_startup) };
        requests.AddRange(_additive.Select(name => _player.Loading.LoadAsync(name, SceneLoadMode.Additive)));
        _startupLoad = Task.WhenAll(requests);
    }

    protected override void OnBeforeUpdate()
    {
        _player.AdvanceLoading();
        if (_startupLoad is not { IsCompleted: true } completed) return;
        completed.GetAwaiter().GetResult();
        _startupLoad = null;
        _splash?.Dispose();
        _splash = null;
    }

    protected override void OnDrawOverlay()
    {
        if (_splash is not { } splash)
        {
            _player.DrawLoading();
            return;
        }
        var imageSize = new Vector2(splash.Width, splash.Height);
        var scaled = imageSize * MathF.Min(Canvas.Size.X / imageSize.X, Canvas.Size.Y / imageSize.Y);
        Canvas.DrawRect(Vector2.Zero, Canvas.Size, new(0, 0, 0, 1));
        Canvas.DrawImage(splash, (Canvas.Size - scaled) / 2, scaled);
    }
    // The scene player does it with the scripts.
    internal override void UpdateUnderwater(IReadOnlyList<Scene> scenes, Vector3 camera) { }

    protected override void OnUpdate()
    {
        if (_startupLoad is not null) return;
        try { _player.Update(Time); }
        catch (Exception error) when (ScriptContext.Blame(error)) { Fail(error); }
    }

    /// <summary>Ends the game because a script threw. <see cref="Application.Run"/> then throws the error.</summary>
    protected virtual void Fail(Exception error)
    {
        _failure = error;
        Session.Fail(error);
        Window.Close();
    }

    protected override void OnUnload()
    {
        _splash?.Dispose();
        EndLaunch();
        _player.Dispose();
        if (_failure is not null) throw new InvalidOperationException("Player update failed.", _failure);
    }
}
