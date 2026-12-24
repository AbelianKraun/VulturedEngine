using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Animation;

/// <summary>
/// A night guard at a bridge. 0 walks up to him and back. Near him the Talk button and E start the conversation of
/// Story/guard.dialogue, whose lines cut between three virtual cameras and whose answers read and change a variable that
/// the saves keep. Paying makes the dialogue call open_gate, and this script raises the bar. 8 plays a cutscene over the
/// same place, and 9 plays a recording with its subtitles and no dialogue at all.
/// </summary>
internal sealed class BridgeStation : KeyScript
{
    private static readonly Vector3 Approach = new(0.4f, 1.6f, 4.2f), LookAt = new(-0.2f, 1.1f, 0);
    private Node _bar = null!;
    private (Vector3 Position, float Yaw, float Pitch)? _home;
    private bool _open;
    private float _raised;

    public override void Start()
    {
        _bar = Node.Find("Gate bar")!;
        App.Dialogue.LineStarted += talk => Log.Info($"Bridge: {talk.Line!.Speaker} says '{talk.Line.Text}'");
        // OnStoryEvent reaches the scripts of the guard, who talks. This one is on the station.
        App.Dialogue.EventRaised += OnStoryEvent;
        App.Dialogue.Chosen += choice => Log.Info($"Bridge: answered '{choice.Text}'");
        App.Dialogue.Ended += _ => Log.Info($"Bridge: talk over, {App.Dialogue.Variables["coins"]} coins left, paid {App.Dialogue.Variables["paid"]}, gate {(_open ? "open" : "closed")}.");
        App.Cutscenes.Ended += film => Log.Info($"Bridge: cutscene over after step {film.Index + 1}, gate {(_open ? "open" : "closed")}.");
        _open = App.Dialogue.Variables["paid"].Flag;
    }

    /// <summary>What <c>do open_gate</c> in the dialogue and the Call steps of the cutscene reach.</summary>
    public override void OnStoryEvent(StoryEvent raised)
    {
        if (raised.Name == "open_gate") _open = true;
        if (raised.Name == "close_gate") _open = false;
    }

    public override void Update(Time time)
    {
        _raised = Math.Clamp(_raised + (_open ? time.Delta : -time.Delta) / 0.8f, 0, 1);
        _bar.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, Easing.Evaluate(EaseType.SineInOut, _raised) * 1.2f);
        if (App.Gui.WantsKeyboard) return;
        if (Pressed(Key.Number0)) Walk();
        if (Pressed(Key.Number8) && App.Cutscenes.Current is null) App.Cutscenes.Play(Node.Find("Bridge film")!);
        if (Pressed(Key.Number9)) App.Subtitles.PlayClip("Story/halt.wav", speaker: "Night guard", color: new(1, 0.78f, 0.34f));
    }

    private void Walk()
    {
        var camera = Scene.MainCamera;
        if (_home is { } home)
        {
            (camera.Position, camera.Yaw, camera.Pitch) = home;
            _home = null;
            return;
        }
        _home = (camera.Position, camera.Yaw, camera.Pitch);
        camera.Position = Vector3.Transform(Approach, Node.WorldMatrix);
        camera.LookAt(Vector3.Transform(LookAt, Node.WorldMatrix));
    }
}
