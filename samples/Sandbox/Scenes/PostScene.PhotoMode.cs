using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>The photo mode of the yard, which <see cref="PhotoStation"/> sets up, and clips of it.</summary>
internal sealed partial class PostScene
{
    private void AddPhotoMode()
    {
        var station = Scene.Root.Add(new Node("Photo station"));
        _runtime.App.AddBehaviour<PhotoStation>(station);
        _runtime.App.AddBehaviour<LastSecondsScript>(station);
    }
}

/// <summary>
/// Photo mode and video clips from script. O opens the ready-made photo mode around the rotor in the middle, with a colour
/// filter, a row and a logo of this script's own, and Y records a clip of the yard until it is pressed again. The files go to
/// the folder Captures beside the game's saves, and the log tells their sizes as read back from the disk.
/// </summary>
internal sealed class PhotoStation : KeyScript
{
    private SettingsRow<bool> _caption = null!;

    public override void Start()
    {
        App.PhotoMode.Enable(new()
        {
            OpenKey = Key.O, SubjectNode = Node.Parent!.Find("Focus rotor")!.Id.ToString(), SubjectHeight = 0,
            MaxDistance = 9, Logo = "Assets/checker.png", Folder = CaptureFolder.Saves,
        });
        App.PhotoMode.Picture = new() { FileName = "yard", Scale = 2 };
        if (App.PhotoMode.Filters.All(filter => filter.Name != "Arcade"))
            App.PhotoMode.Filters.Insert(0, new("Arcade", new() { Saturation = 1.6f, Contrast = 1.2f, Temperature = -0.15f, Tint = 0.35f }));
        _caption = App.PhotoMode.Section(PhotoMode.FramePage).AddToggle("yard.caption", "Name of the yard");
        _caption.Changed += on => App.PhotoMode.Look = App.PhotoMode.Look with { Frame = App.PhotoMode.Look.Frame with { Caption = on ? "The lens yard" : null } };
        App.PhotoMode.OpenChanged += Report;
        App.Captures.PictureSaved += Saved;
        App.Captures.ClipSaved += Saved;
        App.Captures.Failed += reason => Log.Warning($"Photo demo: {reason}");
    }

    public override void Update(Time time)
    {
        if (App.Gui.WantsKeyboard || !Pressed(Key.Y)) return;
        if (App.Captures.IsRecording) _ = App.Captures.StopClip();
        else App.Captures.StartClip(new() { FileName = "yard", Height = 540, FrameRate = 30, Folder = CaptureFolder.Saves });
    }

    private void Report(bool open) => Log.Info(FormattableString.Invariant(
        $"Photo demo: photo mode {(open ? "open" : "closed")}, game speed {App.Time.Scale:0.##}, filter {App.PhotoMode.Look.Filter ?? "None"}."));

    private void Saved(CaptureResult result)
    {
        if (result.Seconds > 0)
        {
            Log.Info(FormattableString.Invariant($"Photo demo: clip of {result.Width}x{result.Height}, {result.Seconds:0.0} s, {result.Frames} frames, {result.DroppedFrames} dropped, by {result.Encoder}, on disk {File.Exists(result.Path)}."));
            return;
        }
        // The size in the header of the file, and how far the camera went from where the game had it.
        var header = new byte[24];
        using (var file = File.OpenRead(result.Path)) file.ReadExactly(header);
        var (width, height) = (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16)), System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20)));
        var moved = Vector3.Distance(App.PhotoMode.Camera.Position, Scene.MainCamera.Position);
        Log.Info(FormattableString.Invariant($"Photo demo: saved {Path.GetFileName(result.Path)} of {width}x{height}, filter {App.PhotoMode.Look.Filter ?? "None"}, camera moved {moved:0.0} m."));
    }

    public override void Stop() => App.PhotoMode.Disable();
}
