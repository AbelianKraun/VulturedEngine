using Vultured;
using Vultured.Audio;
using Vultured.Ui;

namespace Scripts;

/// <summary>
/// Counts the embers, which are the children of this node, writes on the two labels of the scene and opens the settings menu,
/// where the player picks a quality tier and other keys.
/// </summary>
public sealed class Level : Behaviour
{
    [Tooltip("The Label that shows how many embers were found.")]
    public Node? Counter;
    [Tooltip("The Label for the controls and the end of the level.")]
    public Node? Message;
    public string Help = "Move: A D or left stick     Jump: Space or gamepad A     Drop: S or stick down     Settings: Esc";
    [Tooltip("The help on a phone, whose buttons say the rest.")]
    public string TouchHelp = "Pull the stick down to drop through a plank";
    [Range(0, 30), Tooltip("Seconds the help stays on the screen.")]
    public float HelpSeconds = 7;

    private SoundBuffer _pickUp = null!, _fanfare = null!;
    private int _total, _found;
    private float _seconds;

    public bool IsComplete { get; private set; }

    public override void Start()
    {
        _pickUp = App.CreateSound(ToneSynth.Beep(1175, 0.1f, 0.14f));
        _fanfare = App.CreateSound(ToneSynth.Beep(784, 0.5f, 0.2f));
        _total = Node.Children.Count;
        Write(Message, App.Window.IsHandheld ? TouchHelp : Help);
        ShowCount();
        // The level waits while the menu is open.
        App.SettingsMenu.OpenChanged += open => App.Time.Scale = open ? 0 : 1;
    }

    public override void Update(Time time)
    {
        if (App.Input.Action("Settings").Pressed) App.SettingsMenu.Toggle();
        if (IsComplete) return;
        if (_seconds < HelpSeconds && _seconds + time.Delta >= HelpSeconds) Write(Message, "");
        _seconds += time.Delta;
    }

    public void Collect()
    {
        _found++;
        App.PlaySound(_pickUp);
        ShowCount();
    }

    public void Complete()
    {
        if (IsComplete) return;
        IsComplete = true;
        App.PlaySound(_fanfare);
        Write(Message, _found == _total ? "Every ember found. The beacon burns!" : $"The beacon burns! Embers left: {_total - _found}");
        Log.Info($"Level complete: {_found} of {_total} embers in {_seconds:0.0} s.");
    }

    private void ShowCount() => Write(Counter, $"Embers {_found} / {_total}");

    private void Write(Node? label, string text)
    {
        if (label is not null && App.GetWidget<Label>(label) is { } widget) widget.Text = text;
    }
}
