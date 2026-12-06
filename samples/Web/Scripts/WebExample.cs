using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Vultured;
using Silk.NET.Input;

namespace Scripts;

public sealed class WebExample : Behaviour
{
    private bool _soundWasDown;
    private bool _lightWasDown;
    private bool _additiveWasDown;
    private bool _replaceWasDown;
#if VULTURED_BROWSER
    private bool _mouseWasDown;
#endif
    private Task? _sceneChange;

    public override void Start()
    {
        _replaceWasDown = Input.Keyboards[0].IsKeyPressed(Key.R);
    }

    public override void Update(Vultured.Time time)
    {
        var keyboard = Input.Keyboards[0];
        var mouse = Input.Mice[0];
        var mouseDown = mouse.IsButtonPressed(MouseButton.Left);
        var speed = mouseDown ? 2.4f : 0.75f;
#if VULTURED_BROWSER
        if (mouseDown && !_mouseWasDown)
        {
            var ray = Scene.Camera.ScreenPointToRay(mouse.Position, App.ViewportSize);
            if (App.Physics.Raycast(ray) is { } hit && hit.Node.Components?.Surface is { } surface)
                hit.Node.Components = hit.Node.Components with
                {
                    Surface = surface with
                    {
                        EmissiveColor = surface.EmissiveColor == Vector3.Zero ? new(0.35f, 0.12f, 0.02f) : Vector3.Zero,
                    },
                };
        }
        _mouseWasDown = mouseDown;
#endif
        Node.Transform.Rotation *= Quaternion.CreateFromAxisAngle(Vector3.UnitY, speed * time.Delta);

        var soundDown = App.InputBindings.IsDown("Beep");
        if (soundDown && !_soundWasDown) App.PlaySoundEffect("beep.wav", 0.35f);
        _soundWasDown = soundDown;

        var lightDown = keyboard.IsKeyPressed(Key.L);
        if (lightDown && !_lightWasDown)
        {
            if (Scene.PointLights.Count > 0) Scene.PointLights.Clear();
            else Scene.PointLights.Add(new(new(0.7f, 1.8f, 1.3f), new Vector3(1, 0.36f, 0.12f) * 12f, 7));
        }
        _lightWasDown = lightDown;

        var additiveDown = keyboard.IsKeyPressed(Key.A);
        var replaceDown = keyboard.IsKeyPressed(Key.R);
        if (_sceneChange is null || _sceneChange.IsCompleted)
        {
            if (_sceneChange?.Exception is { } error) Log.Error(error.Message);
            _sceneChange = null;
            if (additiveDown && !_additiveWasDown)
                _sceneChange = App.Scenes.Loaded.Contains("Accent")
                    ? App.Scenes.Unload("Accent")
                    : App.Scenes.LoadAsync("Accent", SceneLoadMode.Additive);
            if (replaceDown && !_replaceWasDown)
                _sceneChange = App.Scenes.LoadAsync("Main");
        }
        _additiveWasDown = additiveDown;
        _replaceWasDown = replaceDown;
    }
}

