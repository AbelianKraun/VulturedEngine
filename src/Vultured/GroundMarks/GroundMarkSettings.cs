namespace Vultured;

/// <summary>What feet, wheels and bodies leave in the soft ground of a scene: <see cref="SceneGroundMarks.Settings"/>. Saved with the scene.</summary>
public sealed record GroundMarkSettings
{
    /// <summary>Turns the marks on, and draws soft ground as high as it is deep.</summary>
    public bool Enabled { get; init; }
    /// <summary>Metres around the camera in which marks are drawn, 8 to 64. They fade out over the last tenth.</summary>
    public float Range { get; init; } = 20;
    /// <summary>Metres between two samples of the map, 0.02 to 0.25. Half of it takes four times the memory and time.</summary>
    public float TexelSize { get; init; } = 1f / 32;
    /// <summary>
    /// The most tiles of 64 by 64 samples to keep, 16 to 8192, of some 36 KB each. When there are more, those farthest from
    /// the camera go first.
    /// </summary>
    public int MaxTiles { get; init; } = 1024;
    /// <summary>The snow of the weather, where it lies at full cover. Its depth goes with <see cref="WeatherState.SnowCover"/>.</summary>
    public SurfaceMarks Snow { get; init; } = SurfaceMarks.Snow;
    /// <summary>Metres of depth that falling snow fills in each minute at full strength.</summary>
    public float SnowfallFill { get; init; } = 0.03f;
    /// <summary>Multiplies the speed at which all marks fill in.</summary>
    public float FillSpeed { get; init; } = 1;
    /// <summary>Whether characters leave footprints.</summary>
    public bool Characters { get; init; } = true;
    /// <summary>Whether the wheels of vehicles leave tracks.</summary>
    public bool Vehicles { get; init; } = true;
    /// <summary>Whether dynamic bodies press in where they lie or slide.</summary>
    public bool Bodies { get; init; } = true;
    /// <summary>The most moving bodies looked at in one frame. With more, they take turns.</summary>
    public int MaxBodies { get; init; } = 32;
    /// <summary>Metres between a left and a right footprint of a character without Foot placement.</summary>
    public float Stride { get; init; } = 0.75f;
    /// <summary>Width and length of a footprint in metres.</summary>
    public float FootWidth { get; init; } = 0.12f;
    public float FootLength { get; init; } = 0.3f;
    /// <summary>Whether save games hold the marks.</summary>
    public bool Save { get; init; } = true;

    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public void Validate()
    {
        if (!(Range is >= 8 and <= 64)) throw new ArgumentException("The range of ground marks goes from 8 to 64 m.");
        if (!(TexelSize is >= 0.02f and <= 0.25f)) throw new ArgumentException("The texel size of ground marks goes from 0.02 to 0.25 m.");
        if (MaxTiles is < 16 or > 8192) throw new ArgumentException("Ground marks keep 16 to 8192 tiles.");
        if (Snow is null) throw new ArgumentException("The snow of ground marks cannot be null.");
        Snow.Validate();
        if (!(SnowfallFill >= 0) || !float.IsFinite(SnowfallFill) || !(FillSpeed >= 0) || !float.IsFinite(FillSpeed))
            throw new ArgumentException("Ground marks cannot fill in at a negative speed.");
        if (MaxBodies < 0) throw new ArgumentException("The number of bodies that leave marks cannot be negative.");
        if (!(Stride is >= 0.1f and <= 10)) throw new ArgumentException("The stride of footprints goes from 0.1 to 10 m.");
        if (!(FootWidth is > 0 and <= 5) || !(FootLength is > 0 and <= 5)) throw new ArgumentException("A footprint is up to 5 m wide and long.");
    }
}
