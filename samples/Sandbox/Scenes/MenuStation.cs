using System.Numerics;
using Vultured;

/// <summary>
/// A console whose lights stand for the player's settings. I or a gamepad's Start opens the ready-made settings menu, which this script
/// gives a page of its own. The three columns are as high as the volume of music, effects and voice, and the lamp takes
/// the colour the player chose for it.
/// </summary>
internal sealed class MenuStation : Behaviour
{
    private const string LampKey = "lamp";
    private static readonly string[] Buses = [AudioMixer.MusicBus, AudioMixer.SfxBus, AudioMixer.VoiceBus];
    private static readonly (string Name, Vector3 Color)[] Lamps = [("Amber", new(1, 0.55f, 0.08f)), ("Green", new(0.1f, 0.9f, 0.3f)), ("Blue", new(0.15f, 0.45f, 1))];

    private Node[] _columns = [];
    private Material _lamp = null!;

    public string Status => $"Settings menu: music {App.Mixer[AudioMixer.MusicBus].UserVolume * 100:0} %, {Lamps[App.SettingsMenu.Get(LampKey, 0)].Name} lamp";

    public override void Start()
    {
        _columns = [.. Buses.Select(bus => Node.Find($"Menu {bus}")!)];
        _lamp = Node.Find("Menu lamp")!.MeshRenderer!.Material!;
        // The settings of the game join the ready-made ones and are saved with them.
        App.SettingsMenu.Section("Station").AddChoice(LampKey, "Lamp", [.. Lamps.Select(lamp => lamp.Name)]).Changed += _ => Show();
        App.SettingsMenu.OpenChanged += Report;
        Show();
    }

    private void Report(bool open)
    {
        if (!open) Log.Info(FormattableString.Invariant($"Menu station: closed with {Status}, {App.Window.FrameRateCap} fps cap, contrast {App.Options.HighContrast}, Hop on {App.Input.Action("Hop").Bindings[0].Path}."));
    }

    public override void Update(Time time)
    {
        if (App.Input.Action("Settings").Pressed) App.SettingsMenu.Open();
        Show();
    }

    private void Show()
    {
        for (var index = 0; index < _columns.Length; index++)
        {
            var height = 0.04f + 0.7f * App.Mixer[Buses[index]].UserVolume;
            _columns[index].Transform.Scale = _columns[index].Transform.Scale with { Y = height };
            _columns[index].Transform.Position = _columns[index].Transform.Position with { Y = 0.5f + height / 2 };
        }
        _lamp.EmissiveColor = Lamps[App.SettingsMenu.Get(LampKey, 0)].Color * 2;
    }

    public override void Stop()
    {
        App.SettingsMenu.OpenChanged -= Report;
        App.SettingsMenu.Close();
    }
}
