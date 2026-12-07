using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class CamerasScene : DemoScene
{
    private ViewTexture _feed = null!;
    private View _offscreen = null!;
    private View[] _views = [];
    private Node _rotor = null!;

    public override string Name => "cameras";
    public override string Description => "Viewport multipli, monitor nella scena e anteprima 3D nel Canvas2D.";

    protected override void OnLoad()
    {
        PlaceCamera(new(4.4f, 2.6f, 6.8f), new(0, 1.15f, -0.5f));
        AddGround(new(0.34f, 0.41f, 0.49f, 1));
        var teal = Paint(new(0.07f, 0.58f, 0.66f, 1), 0.45f, 0.28f);
        var orange = Paint(new(0.96f, 0.36f, 0.09f, 1), 0.2f, 0.33f);
        var dark = Paint(new(0.033f, 0.049f, 0.069f, 1), 0.5f, 0.55f);
        Add("Pedestal", Shared.Cube, dark, new(-1.6f, 0.23f, 0.4f), new(1.7f, 0.46f, 1.7f));
        _rotor = Add("Inspection model", Shared.Cube, teal, new(-1.6f, 1.12f, 0.4f), new(0.91f));
        Add("Reference", Shared.Sphere, orange, new(0.05f, 0.51f, 0.25f));

        _feed = Own(Renderer.CreateViewTexture(384, 240, "Inspection camera"));
        _offscreen = new View(Aim(new(-3.8f, 2.25f, 3), new(-1.25f, 0.95f, 0.4f)))
        {
            Target = _feed,
            LayerMask = 1,
            Order = -1,
        };
        var monitor = Add("Monitor panel", Shared.Cube, Own(Renderer.CreateViewMaterial(_feed)),
            new(1.7f, 1.52f, -1.0f), new(2.4f, 1.5f, 0.06f));
        monitor.LayerMask = 2;
        Add("Monitor bezel", Shared.Cube, dark, new(1.7f, 1.52f, -1.1f), new(2.57f, 1.67f, 0.12f)).LayerMask = 2;
        Add("Monitor stand", Shared.Cube, dark, new(1.7f, 0.39f, -1.08f), new(0.32f, 0.78f, 0.44f)).LayerMask = 2;

        _views = [new View(Scene.MainCamera),
            new View(Aim(new(-5, 3.2f, 5), new(0, 0.9f, 0))),
            new View(Aim(new(6, 4.5f, 1), new(0, 1, 0))),
            new View(Aim(new(0, 7, 0.6f), new(-0.2f, 0, 0)))];
        SetLayout(2);
    }

    private static Camera Aim(Vector3 position, Vector3 target)
    {
        var camera = new Camera { Position = position };
        camera.LookAt(target);
        return camera;
    }

    private void SetLayout(int count)
    {
        Scene.Views.Clear();
        Scene.Views.Add(_offscreen);
        for (var i = 0; i < count; i++)
        {
            var viewport = count switch
            {
                2 => new ViewportRect(i * 0.5f, 0, 0.5f, 1),
                4 => new ViewportRect((i % 2) * 0.5f, (i / 2) * 0.5f, 0.5f, 0.5f),
                _ => ViewportRect.Full,
            };
            _views[i].Viewport = viewport;
            _views[i].Camera.Viewport = viewport;
            Scene.Views.Add(_views[i]);
        }
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.Number1) SetLayout(1);
        if (key == Key.Number2) SetLayout(2);
        if (key == Key.Number4) SetLayout(4);
    }

    public override void Update(float deltaSeconds)
    {
        _rotor.Transform.Rotation = Quaternion.CreateFromYawPitchRoll((float)Time.Total * 0.7f, 0.22f, 0.13f);
        var canvas = App.Canvas;
        var position = new Vector2(canvas.Size.X - 242, 18);
        canvas.DrawRect(position - new Vector2(8), new(232, 173), new(0.035f, 0.051f, 0.072f, 0.96f));
        canvas.DrawText("Camera di ispezione", position, 16, Vector4.One);
        canvas.DrawImage(_feed, position + new Vector2(0, 26), new(216, 135));
        DrawHint("1 / 2 / 4  Viewport    WASD + mouse  Camera principale");
    }
}
