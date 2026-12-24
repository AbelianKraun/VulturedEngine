using System.Numerics;
using Vultured;
using Vultured.Ui;
using Silk.NET.Input;

/// <summary>
/// Post-processing and particle effects in one yard: depth of field, motion blur and a blurred GUI backdrop over
/// spinning rotors and a bending ribbon, with an additive spark fountain, alpha smoke, a campfire whose raymarched
/// flame drives a flickering point light, and a pressure washer spraying a flat fan of streaks (P shows it). G shows the 2D
/// groundwork bay: pixel art under a point light through an orthographic camera, with neutral tone mapping. X walks from a
/// sunlit courtyard into a dark hall through two Post volumes with automatic exposure. B compares the tone curves on
/// saturated glowing swatches. U steps through the quality tiers and I turns automatic quality on (<see cref="QualityDemo"/>). O opens the photo mode and Y records a clip (<see cref="PhotoStation"/>). R holds the last seconds and then saves them (<see cref="LastSecondsScript"/>). With <c>--look-at-sun</c> the camera stands still and aims near the sun past
/// a row of slats, with depth of field and motion blur off, for god rays and the lens flare.
/// </summary>
internal sealed partial class PostScene : DemoScene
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
    private SceneRuntime _runtime = null!;
    private QualityDemo _quality = null!;

    public override string Name => "post";
    public override string Description =>
        "Depth of field, motion blur and a blurred GUI backdrop, with sparks, smoke, a campfire, a pressure washer's streaking fan and a 2D pixel-art bay in an orthographic view, a walk through two Post volumes with automatic exposure and the tone curves side by side, quality tiers and the automatic mode, and a photo mode with video clips; with --look-at-sun, god rays and lens flare.";
    public override bool FreeCamera => !_cameraToggle.Checked;
    private PostProcessSettings Settings => Scene.Rendering.PostProcessing;

    protected override void OnLoad()
    {
        var lens = !Options.LookAtSun;
        Settings.DepthOfField = lens;
        Settings.FocusDistance = 5.2f;
        Settings.FocalLength = 100;
        Settings.Aperture = 1.4f;
        Settings.Autofocus = false;
        Settings.MotionBlur = lens;
        Settings.ShutterAngle = 300;
        Settings.MotionBlurMaxRadius = 24;
        Settings.BackgroundBlurRadius = 26;

        AddGround(new(0.30f, 0.39f, 0.53f, 1));
        _runtime = Own(new SceneRuntime(App, Scene, assets: new() { ResolveTexture = key => key == "Assets/checker.png" ? Shared.Checker : null }));
        AddLensTargets();
        AddParticleEmitters();
        AddCampfire();
        AddPressureWasher();
        AddPixelArtBay();
        AddPostVolumeHouse();
        AddToneCurves();
        AddPhotoMode();
        _quality = _runtime.App.AddBehaviour<QualityDemo>(Scene.Root.Add(new Node("Quality")));
        if (Options.LookAtSun) AddSlats();
        AddPanel(lens);
        if (lens) UpdateCamera();
    }

    /// <summary>Spinning rotors at three depths, a focus sphere, the bending ribbon and a back row of lit columns.</summary>
    private void AddLensTargets()
    {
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
    }

    private void AddParticleEmitters()
    {
        // Additive sparks: HDR colours above 1 make them glow and feed the bloom.
        Scene.Emitters.Add(new ParticleEmitter(maxParticles: 2000, seed: 1)
        {
            Position = new Vector3(-2.0f, 0.05f, -3.0f),
            Rate = 220,
            LifetimeMin = 0.8f,
            LifetimeMax = 1.5f,
            Direction = Vector3.UnitY,
            ConeAngle = 0.4f,
            SpeedMin = 3f,
            SpeedMax = 5.5f,
            Gravity = new Vector3(0, -9.8f, 0),
            StartSize = 0.14f,
            EndSize = 0.03f,
            StartColor = new Vector4(14f, 5f, 1f, 1f),
            EndColor = new Vector4(2f, 0.2f, 0f, 0f),
            Blend = ParticleBlend.Additive,
        });

        // Alpha smoke: grey puffs that widen and fade as they rise.
        Scene.Emitters.Add(new ParticleEmitter(maxParticles: 300, seed: 2)
        {
            Position = new Vector3(3.4f, 0.1f, -3.4f),
            Rate = 14,
            LifetimeMin = 3f,
            LifetimeMax = 5f,
            Direction = Vector3.UnitY,
            ConeAngle = 0.18f,
            SpeedMin = 0.8f,
            SpeedMax = 1.4f,
            Gravity = new Vector3(0.15f, 0.2f, 0),
            Drag = 0.3f,
            SpinMax = 0.6f,
            StartSize = 0.5f,
            EndSize = 2.4f,
            StartColor = new Vector4(0.35f, 0.35f, 0.38f, 0.55f),
            EndColor = new Vector4(0.7f, 0.7f, 0.72f, 0f),
            Blend = ParticleBlend.Alpha,
        });
    }

    /// <summary>Three logs under a volumetric flame, with a red sphere and a stone beside it to catch its light.</summary>
    private void AddCampfire()
    {
        var campfire = new Vector3(2.4f, 0f, -1.1f);
        var wood = Paint(new Vector4(0.22f, 0.12f, 0.06f, 1), roughness: 0.9f);
        var log = Own(Mesh.Create(Device, MeshData.Cylinder()));
        foreach (var yaw in (ReadOnlySpan<float>)[0.4f, 2.0f, 3.6f])
        {
            var node = Add("Log", log, wood, campfire + new Vector3(0, 0.07f, 0), new Vector3(0.12f, 0.7f, 0.12f));
            node.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(yaw, 0, MathF.PI / 2);
        }
        Scene.Flames.Add(new VolumetricFlame { Position = campfire + new Vector3(0, 0.1f, 0), Radius = 0.4f, Height = 1.9f, Seed = 3f });

        var red = Paint(new Vector4(0.9f, 0.15f, 0.1f, 1), roughness: 0.25f);
        Add("Red sphere", Shared.Sphere, red, campfire + new Vector3(-1.0f, 0.5f, -1.0f));
        Add("Stone", Shared.Cube, Paint(new Vector4(0.6f, 0.6f, 0.62f, 1), roughness: 0.8f), campfire + new Vector3(1.0f, 0.4f, 0.3f), new Vector3(0.8f));
    }

    /// <summary>Aims the still camera off to one side of and below the sun, past slats whose gaps let shafts through.</summary>
    private void AddSlats()
    {
        var start = new Vector3(3.2f, 2.2f, 4.2f);
        var towardSun = Vector3.Normalize(-SunDirection);
        var sideways = Vector3.Normalize(Vector3.Cross(towardSun, Vector3.UnitY));
        // The sun sits in the upper right of the picture, not on the flare's axis.
        PlaceCamera(start, start + towardSun * 100f - sideways * 35f - Vector3.UnitY * 30f);
        var red = Paint(new Vector4(0.9f, 0.15f, 0.1f, 1), roughness: 0.25f);
        for (var i = -3; i <= 3; i++)
            Add("Slat", Shared.Cube, red, start + towardSun * 6f + sideways * (i * 0.7f - 0.4f), new Vector3(0.2f, 12f, 0.2f));
    }

    private void AddPanel(bool cameraPath)
    {
        _panel = App.Gui.Root.Add(new Panel
        {
            BackgroundBlur = true, Width = 260, HorizontalAlign = Align.End, VerticalAlign = Align.Center,
            Margin = new Thickness(22),
        });
        var stack = _panel.Add(new Stack { Spacing = 7 });
        stack.Add(new Label("Lens") { Style = LabelStyle.Title });
        _focusLabel = stack.Add(new Label(""));
        _focus = stack.Add(new Slider(1, 14, Settings.FocusDistance, step: 0.1f));
        _focus.ValueChanged += value =>
        {
            Settings.Autofocus = false;
            Settings.FocusDistance = value;
        };
        _dofToggle = stack.Add(new Checkbox("Depth of field", Settings.DepthOfField));
        _dofToggle.ValueChanged += value => Settings.DepthOfField = value;
        _motionToggle = stack.Add(new Checkbox("Motion blur", Settings.MotionBlur));
        _motionToggle.ValueChanged += value => Settings.MotionBlur = value;
        _cameraToggle = stack.Add(new Checkbox("Camera on path", cameraPath));
        _cameraToggle.ValueChanged += on =>
        {
            if (on && (_bay.IsShown || _walk.IsShown))
            {
                LeavePixelArtBay();
                LeavePostVolumeHouse();
                _cameraToggle.Checked = true;
            }
            Renderer.ResetScreenSpaceHistory();
        };
    }

    private void UpdateCamera()
    {
        var phase = _pathTime * 1.35f;
        PlaceCamera(new(0.52f * MathF.Sin(phase), 1.67f + 0.13f * MathF.Sin(phase * 2), 5.85f),
            new(0.34f + 0.21f * MathF.Cos(phase), 1.10f, -0.5f));
    }

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
        FollowStations();
        _panel.Visible = !_curves.IsShown;
        // The photo mode has the camera while it is open.
        if (_cameraToggle.Checked && !_runtime.App.PhotoMode.IsOpen)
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
        _focusLabel.Text = Settings.Autofocus ? "Focus at centre" : FormattableString.Invariant($"Focus at {Settings.FocusDistance:F1} m");
        DrawHint("C  Camera path    M  Motion blur    D  Depth of field    F  Autofocus    P  Pressure washer    N  Fan width    V  Streaks    G  2D view    H  Sprite filter    T  Tone mapping    X  Post volumes");
        if (!_walk.IsShown) DrawHint($"B  Tone curves    U  Quality tier    I  Automatic quality    {_quality.Status}    O  Photo mode    Y  Clip    R  Last seconds", line: 1);
        if (_walk.IsShown) DrawHint($"J  Hall volume    K  Automatic exposure    L  Colour table    {_walk.Status}", line: 1);
    }

    public override void KeyDown(Key key)
    {
        if (key is Key.C or Key.G or Key.X or Key.P) _curves.Show(false);
        switch (key)
        {
            case Key.C when _bay.IsShown || _walk.IsShown:
                LeavePixelArtBay();
                LeavePostVolumeHouse();
                _cameraToggle.Checked = true;
                break;
            case Key.C: _cameraToggle.Toggle(); break;
            case Key.M: _motionToggle.Toggle(); break;
            case Key.D: _dofToggle.Toggle(); break;
            case Key.F: Settings.Autofocus = !Settings.Autofocus; break;
            // Their Behaviours take the camera; the other one gives it back first.
            case Key.G: LeavePostVolumeHouse(); break;
            case Key.X: LeavePixelArtBay(); break;
            case Key.P:
                LeavePixelArtBay();
                LeavePostVolumeHouse();
                ShowPressureWasher();
                break;
        }
    }

    protected override void OnUnload()
    {
        App.Gui.Root.Remove(_panel);
    }
}
