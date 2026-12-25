using Silk.NET.Input;
using Vultured;

/// <summary>Starts the scene over for a session. The scenes are built by code, so a session always starts from the beginning.</summary>
internal sealed partial class Sandbox : ISessionStage
{
    IInputContext ISessionStage.Devices => Input;
    /// <summary>The scenes keep their saves to themselves, so none reaches a recording.</summary>
    ISaveStorage ISessionStage.Saves { get; } = new NoSaves();
    IReadOnlyList<AppServices> ISessionStage.Scenes => _current!.SessionScenes;
    string? ISessionStage.CaptureState() => null;

    SessionStart ISessionStage.Describe() => new()
    {
        Game = "Sandbox", Created = DateTimeOffset.UtcNow, Platform = PlaySession.Platform, Scene = _current!.Name, Width = Window.Size.X, Height = Window.Size.Y,
        Seed = Options.Deterministic ? 1 : Random.Shared.Next(), FixedStep = Time.FixedStep,
    };

    void ISessionStage.Restart(SessionStart start)
    {
        EnterSession();
        Session.Input!.Keyboards[0].KeyDown += (_, key, _) =>
        {
            if (!DebugUiWantsKeyboard && !Gui.WantsKeyboard) _current?.KeyDown(key);
        };
        SwitchTo(SceneRegistry.IndexOf(start.Scene));
    }

    private sealed class NoSaves : ISaveStorage
    {
        public string Location => "";
        public string[] List(string folder) => [];
        public string? Read(string name) => null;
        public void Write(string name, string text) { }
        public bool Delete(string name) => false;
    }
}
