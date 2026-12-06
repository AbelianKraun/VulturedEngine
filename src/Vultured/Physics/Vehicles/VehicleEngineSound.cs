namespace Vultured.Physics;

/// <summary>
/// Procedural engine audio for a <see cref="Vehicle"/>: one looped <see cref="ToneSynth.EngineLoop"/> buffer whose pitch
/// follows the engine rpm and whose volume follows the throttle. Positional at the chassis. Silent without a sound card.
/// </summary>
public sealed class VehicleEngineSound : IDisposable
{
    /// <summary>Engine speed the synthesised loop represents (50 firing pulses per second on four cylinders).</summary>
    public const float ReferenceRpm = 1500;

    private readonly SoundBuffer _buffer;
    private readonly AudioSource _source;

    public VehicleEngineSound(AudioDevice device)
    {
        _buffer = new SoundBuffer(device, ToneSynth.EngineLoop(ReferenceRpm / 60 * 2));
        _source = new AudioSource(device, _buffer) { Loop = true, Gain = 0, ReferenceDistance = 4, MaxDistance = 80 };
        _source.Play();
    }

    /// <summary>Overall loudness at full throttle.</summary>
    public float Volume { get; set; } = 0.5f;

    public void Update(Vehicle vehicle)
    {
        _source.Pitch = Math.Clamp(vehicle.EngineRpm / ReferenceRpm, 0.3f, 8f);
        _source.Gain = Volume * (0.35f + 0.65f * vehicle.Throttle);
        vehicle.Body.GetInterpolatedPose(vehicle.World.Alpha, out var position, out _);
        _source.Position = position;
    }

    public void Dispose()
    {
        _source.Dispose();
        _buffer.Dispose();
    }
}
