using Silk.NET.Input;
using Vultured;

/// <summary>
/// Saves what has just happened. R starts to hold the last seconds of the game in memory, and every R after that saves them
/// as a clip and goes on holding, as does another script with <see cref="KeepOrSave"/>. Taking the script away stops it.
/// </summary>
internal sealed class LastSecondsScript : Behaviour
{
    public float Seconds = 10;
    public ClipSettings Settings = new() { FileName = "last", Height = 540, FrameRate = 30, Folder = CaptureFolder.Saves };

    private bool _held;

    public override void Update(Time time)
    {
        var held = Input is { Keyboards.Count: > 0 } && Input.Keyboards[0].IsKeyPressed(Key.R);
        if (held && !_held && !App.Gui.WantsKeyboard) KeepOrSave();
        _held = held;
    }

    public void KeepOrSave()
    {
        if (App.Captures.KeptSeconds == 0) App.Captures.KeepLast(Seconds, Settings);
        else _ = App.Captures.SaveLast();
    }

    public override void Stop() => App.Captures.KeepLast(0);
}
