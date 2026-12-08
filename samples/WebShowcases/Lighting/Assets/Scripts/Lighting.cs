using Vultured;
using Silk.NET.Input;

namespace Showcases;

public sealed class Lighting : Behaviour
{
    private Node? _light;

    public override void Start()
    {
        _light = Scene.Root.Find("Switchable light");
        Input.Keyboards[0].KeyDown += OnKeyDown;
        Input.Mice[0].MouseDown += OnMouseDown;
    }

    public override void Stop()
    {
        Input.Keyboards[0].KeyDown -= OnKeyDown;
        Input.Mice[0].MouseDown -= OnMouseDown;
    }

    private void OnKeyDown(IKeyboard keyboard, Key key, int scanCode)
    {
        if (key == Key.L) Toggle();
    }

    private void OnMouseDown(IMouse mouse, MouseButton button)
    {
        if (button == MouseButton.Left) Toggle();
    }

    private void Toggle()
    {
        if (_light is { } light) light.Visible = !light.Visible;
    }
}
