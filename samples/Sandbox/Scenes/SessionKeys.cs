using Silk.NET.Input;
using Vultured;

/// <summary>
/// Records the game and plays it again. One key starts the scene over and records it from there, one ends the recording and
/// one replays it. The scene starts over for each, and this behaviour with it, so what the recording was is in
/// <see cref="PlaySession.Last"/> and not in a field here.
/// </summary>
internal sealed class SessionKeys : KeyScript
{
    public Key Record = Key.Number7;
    public Key Finish = Key.Number8;
    public Key Replay = Key.Number9;
    /// <summary>What the replay compares with the recording. Empty for the whole scene.</summary>
    public Node[] Check = [];

    public string Status => App.Session.State switch
    {
        PlaySessionState.Recording => FormattableString.Invariant($"RECORDING  {App.Session.Seconds:0.0} s"),
        PlaySessionState.Replaying => FormattableString.Invariant($"REPLAY  {App.Session.Seconds:0.0} of {App.Session.Last!.Duration:0.0} s, ") + (App.Session.Divergence is null ? "the same so far" : "not the same"),
        _ when App.Session.Result is { } result => result.Matches ? "The replay did exactly the same" : $"The replay went another way from {result.Divergence}",
        _ when App.Session.Last is { } last => FormattableString.Invariant($"{last.Duration:0.0} s recorded in {last.Bytes / 1024.0:0.0} KB"),
        _ => "Nothing recorded yet",
    };

    // The session forgets the handler when the scene starts over, and the new scene adds its own.
    public override void Start() => App.Session.Ended += result => Log.Info($"Session demo: the replay {(result.Matches ? "did exactly the same" : "went another way")} over {result.Frames} frames.");

    public override void Update(Time time)
    {
        var (record, finish, replay) = (Pressed(Record), Pressed(Finish), Pressed(Replay));
        switch (App.Session.State)
        {
            case PlaySessionState.Recording when finish:
                var recording = App.Session.Stop()!;
                Log.Info($"Session demo: Behaviour recorded {recording.Frames} frames in {recording.Bytes} bytes.");
                break;
            // A replay presses the recorded keys, these among them. They must not start anything again.
            case PlaySessionState.Idle when record:
                App.Session.Record(new() { FromStart = true, Check = Check });
                break;
            case PlaySessionState.Idle when replay && App.Session.Last is { } last:
                App.Session.Replay(last);
                break;
        }
    }
}
