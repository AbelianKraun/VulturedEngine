namespace Vultured;

/// <summary>Optional hardware ray effects. Unsupported devices keep the raster lighting path.</summary>
public sealed class RayTracingSettings
{
    private float _sunRadius = 0.015f;
    private float _localLightRadius = 0.15f;
    private float _probeHysteresis = 0.94f;
    private float _reflectionRoughness = 0.32f;
    private float _reflectionDistance = 50;

    /// <summary>Builds the acceleration structures even with all ray effects disabled.</summary>
    public bool BuildGeometry { get; set; }

    public bool Shadows { get; set; }
    /// <summary>Angular radius of the sun in radians.</summary>
    public float SunRadius
    {
        get => _sunRadius;
        set => _sunRadius = float.IsFinite(value) ? Math.Clamp(value, 0, 0.25f) : 0;
    }
    /// <summary>Radius of point and spot emitters in world units.</summary>
    public float LocalLightRadius
    {
        get => _localLightRadius;
        set => _localLightRadius = float.IsFinite(value) ? Math.Max(0, value) : 0;
    }
    public byte Mask { get; set; } = byte.MaxValue;
    public bool DiffuseGlobalIllumination { get; set; }
    public bool DebugProbes { get; set; }
    public bool Reflections { get; set; }
    public float ReflectionRoughness
    {
        get => _reflectionRoughness;
        set => _reflectionRoughness = float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
    }
    public float ReflectionDistance
    {
        get => _reflectionDistance;
        set => _reflectionDistance = float.IsFinite(value) ? Math.Max(0.1f, value) : 50;
    }
    public ProbeGrid? Probes { get; set; }
    public float ProbeHysteresis
    {
        get => _probeHysteresis;
        set => _probeHysteresis = float.IsFinite(value) ? Math.Clamp(value, 0, 0.99f) : 0;
    }
}
