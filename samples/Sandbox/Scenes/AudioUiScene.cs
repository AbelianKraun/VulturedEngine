using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>Audio and the 2D canvas: a beep on B, a quiet positional hum at a spark fountain, and a small HUD.</summary>
internal sealed class AudioUiScene : DemoScene
{
    private static readonly Vector3 SparkFountain = new(-1.5f, 0.05f, -0.8f);

    private AudioSource _beep = null!;

    public override string Name => "audio-ui";
    public override string Description => "Audio e HUD 2D: B suona un beep, avvicinati alle scintille per sentire il ronzio 3D.";

    protected override void OnLoad()
    {
        PlaceCamera(new Vector3(3.2f, 2.2f, 4.2f), new Vector3(0, 0.4f, 0));
        AddGround();
        Scene.Emitters.Add(new ParticleEmitter(maxParticles: 2000, seed: 1)
        {
            Position = SparkFountain,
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

        var audio = App.Audio;
        var beepSound = Own(new SoundBuffer(audio, ToneSynth.Beep(880f, 0.25f)));
        _beep = Own(new AudioSource(audio, beepSound) { Gain = 0.4f });

        // Positional sounds need mono buffers. Quiet, and it fades out within a few metres of the sparks.
        var emberSound = Own(new SoundBuffer(audio, ToneSynth.EmberLoop()));
        var ember = Own(new AudioSource(audio, emberSound)
        {
            Loop = true,
            Gain = 0.25f,
            Position = SparkFountain,
            ReferenceDistance = 1.5f,
            MaxDistance = 25f,
        });
        ember.Play();
        Log.Info($"Audio: ember loop playing={ember.IsPlaying}");
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.B) _beep.Play();
    }

    public override void Update(float deltaSeconds)
    {
        var canvas = App.Canvas;
        var size = canvas.Size;
        if (size.X <= 0 || size.Y <= 0) return;

        var white = new Vector4(1f, 1f, 1f, 1f);
        var shadow = new Vector4(0f, 0f, 0f, 0.65f);

        const string title = "Vultured Sandbox";
        var titleSize = canvas.MeasureText(title, 32);
        var titlePosition = new Vector2(size.X / 2, 16);
        canvas.DrawRect(titlePosition - new Vector2(titleSize.X / 2 + 14, 8), titleSize + new Vector2(28, 16), new Vector4(0f, 0f, 0f, 0.7f));
        canvas.DrawText(title, titlePosition + new Vector2(2, 2), 32, shadow, TextAlign.Center);
        canvas.DrawText(title, titlePosition, 32, white, TextAlign.Center);

        // A crosshair with a dark outline, so it shows against both sky and ground.
        var centre = new Vector2(MathF.Round(size.X / 2), MathF.Round(size.Y / 2));
        foreach (var (extent, colour) in (ReadOnlySpan<(float, Vector4)>)[(2f, new Vector4(0, 0, 0, 0.8f)), (0f, white)])
        {
            canvas.DrawRect(centre + new Vector2(-9 - extent, -1 - extent), new Vector2(18 + extent * 2, 2 + extent * 2), colour);
            canvas.DrawRect(centre + new Vector2(-1 - extent, -9 - extent), new Vector2(2 + extent * 2, 18 + extent * 2), colour);
        }

        const string hint = "B  beep      Walk towards the sparks to hear the 3D hum";
        var hintSize = canvas.MeasureText(hint, 18);
        var hintPosition = new Vector2(16, size.Y - hintSize.Y - 16);
        canvas.DrawRect(hintPosition - new Vector2(10, 6), hintSize + new Vector2(20, 12), new Vector4(0f, 0f, 0f, 0.7f));
        canvas.DrawText(hint, hintPosition, 18, new Vector4(1f, 0.72f, 0.2f, 1f));
    }
}
