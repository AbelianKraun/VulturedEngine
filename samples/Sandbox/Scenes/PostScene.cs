using System.Numerics;
using Vultured;
using Vultured.Ui;
using Silk.NET.Input;

internal sealed class PostScene : DemoScene
{
    private readonly List<Node> _spinners = [];
    private Panel _panel = null!;
    private Slider _focus = null!;
    private Label _focusLabel = null!;
    private Checkbox _motionToggle = null!;
    private Checkbox _cameraToggle = null!;
    private Checkbox _dofToggle = null!;
    private float _pathTime;
    private Model _ribbon = null!;
    private AnimationClip _bend = null!;

    public override string Name => "post";
    public override string Description => "Profondità di campo, motion blur e sfondo GUI sfocato.";
    public override bool FreeCamera => !_cameraToggle.Checked;
    private PostProcessSettings Settings => Scene.Rendering.PostProcessing;

    protected override void OnLoad()
    {
        Settings.DepthOfField = true;
        Settings.FocusDistance = 5.2f;
        Settings.FocalLength = 100;
        Settings.Aperture = 1.4f;
        Settings.Autofocus = false;
        Settings.MotionBlur = true;
        Settings.ShutterAngle = 300;
        Settings.MotionBlurMaxRadius = 24;
        Settings.BackgroundBlurRadius = 26;

        AddGround(new(0.30f, 0.39f, 0.53f, 1));
        var teal = Paint(new(0.10f, 0.70f, 0.59f, 1), 0.25f, 0.28f);
        var gold = Paint(new(0.98f, 0.52f, 0.10f, 1), 0.24f, 0.28f);
        var blue = Paint(new(0.30f, 0.42f, 0.90f, 1), 0.22f, 0.35f);
        var pale = Paint(new(0.76f, 0.85f, 1f, 1), roughness: 0.4f);
        _spinners.Add(Add("Near rotor", Shared.Cube, gold, new(-1.3f, 1.02f, 2.8f), new(1.05f, 0.28f, 0.50f)));
        _spinners.Add(Add("Focus rotor", Shared.Cube, teal, new(0, 0.95f, 0.7f), new(1.35f, 0.32f, 0.60f)));
        _spinners.Add(Add("Far rotor", Shared.Cube, blue, new(2.2f, 1.2f, -2.6f), new(1.8f, 0.35f, 0.75f)));
        Add("Focus sphere", Shared.Sphere, pale, new(0, 0.96f, 0.7f), new(0.72f));

        var fixture = SkinnedGltfFixture.Import();
        _ribbon = Own(Model.Create(Device, Renderer, fixture));
        _bend = fixture.Animations[0];
        _ribbon.Root.Transform.Position = new(-2.2f, 0.1f, 0.1f);
        _ribbon.FindNode("Ribbon")!.MeshRenderer!.Material = Paint(new(0.82f, 0.19f, 0.51f, 1), roughness: 0.35f);
        Scene.Root.Add(_ribbon.Root);

        var warmLamp = Paint(new(1, 0.74f, 0.28f, 1));
        warmLamp.EmissiveColor = new(3.2f, 1.4f, 0.32f);
        var coolLamp = Paint(new(0.42f, 0.67f, 1, 1));
        coolLamp.EmissiveColor = new(0.8f, 1.5f, 3f);
        for (var i = 0; i < 13; i++)
        {
            var x = (i - 6) * 0.82f;
            var height = 1.6f + 0.48f * (i % 4);
            var position = new Vector3(x, height / 2, -4.7f - 0.22f * (i % 3));
            Add($"Column {i}", Shared.Cube, i % 2 == 0 ? blue : teal, position, new(0.32f, height, 0.32f));
            Add($"Lamp {i}", Shared.Sphere, i % 2 == 0 ? warmLamp : coolLamp,
                position with { Y = height + 0.22f }, new(0.16f));
        }

        _panel = App.Gui.Root.Add(new Panel
        {
            BackgroundBlur = true, Width = 260, HorizontalAlign = Align.End, VerticalAlign = Align.Center,
            Margin = new Thickness(22),
        });
        var stack = _panel.Add(new Stack { Spacing = 7 });
        stack.Add(new Label("Obiettivo") { Style = LabelStyle.Title });
        _focusLabel = stack.Add(new Label(""));
        _focus = stack.Add(new Slider(1, 14, Settings.FocusDistance, step: 0.1f));
        _focus.ValueChanged += value =>
        {
            Settings.Autofocus = false;
            Settings.FocusDistance = value;
        };
        _dofToggle = stack.Add(new Checkbox("Profondità di campo", true));
        _dofToggle.ValueChanged += value => Settings.DepthOfField = value;
        _motionToggle = stack.Add(new Checkbox("Motion blur", true));
        _motionToggle.ValueChanged += value => Settings.MotionBlur = value;
        _cameraToggle = stack.Add(new Checkbox("Camera sul percorso", true));
        _cameraToggle.ValueChanged += _ => Renderer.ResetScreenSpaceHistory();
        UpdateCamera();
    }

    private void UpdateCamera()
    {
        var phase = _pathTime * 1.35f;
        PlaceCamera(new(0.52f * MathF.Sin(phase), 1.67f + 0.13f * MathF.Sin(phase * 2), 5.85f),
            new(0.34f + 0.21f * MathF.Cos(phase), 1.10f, -0.5f));
    }

    public override void Update(float deltaSeconds)
    {
        if (_cameraToggle.Checked)
        {
            _pathTime += deltaSeconds;
            UpdateCamera();
        }
        for (var i = 0; i < _spinners.Count; i++)
        {
            var rotation = (float)Time.Total * (6f + i * 1.7f);
            _spinners[i].Transform.Rotation = Quaternion.CreateFromYawPitchRoll(rotation, rotation * 0.31f, rotation * 0.42f);
        }
        var bend = (1 - MathF.Cos((float)Time.Total * 7f)) * 0.5f;
        _ribbon.SampleAnimation(_bend, bend, loop: false);
        _motionToggle.Checked = Settings.MotionBlur;
        _dofToggle.Checked = Settings.DepthOfField;
        _focus.Value = Settings.FocusDistance;
        _focusLabel.Text = Settings.Autofocus ? "Fuoco al centro" : FormattableString.Invariant($"Fuoco a {Settings.FocusDistance:F1} m");
        DrawHint("C  Percorso camera    M  Motion blur    D  Profondità di campo    F  Autofocus");
    }

    public override void KeyDown(Key key)
    {
        switch (key)
        {
            case Key.C: _cameraToggle.Toggle(); break;
            case Key.M: _motionToggle.Toggle(); break;
            case Key.D: _dofToggle.Toggle(); break;
            case Key.F: Settings.Autofocus = !Settings.Autofocus; break;
        }
    }

    protected override void OnUnload()
    {
        App.Gui.Root.Remove(_panel);
    }
}
