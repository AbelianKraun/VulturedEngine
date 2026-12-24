using System.Numerics;
#if !VULTURED_BROWSER
using Vultured.Physics.Soft;

#endif
namespace Vultured;

public enum ClothPin { None, FirstColumn, FirstRow, Corners }

public sealed record ClothSettings
{
    public float Width { get; init; } = 2;
    public float Length { get; init; } = 2;
    public int Columns { get; init; } = 20;
    public int Rows { get; init; } = 20;
    public float Density { get; init; } = 0.2f;
    public float StretchCompliance { get; init; }
    public float BendCompliance { get; init; } = 1000;
    public ClothPin Pin { get; init; } = ClothPin.FirstColumn;
    public Vector4 Color { get; init; } = new(0.55f, 0.34f, 0.12f, 1);
    /// <summary>Share of the wind's speed that reaches the cloth: 0 hangs still.</summary>
    public float WindInfluence { get; init; } = 1;
    /// <summary>Whether the scene's global wind blows the cloth too, or only its Wind zones.</summary>
    public bool GlobalWind { get; init; }

    public void Validate()
    {
        if (Columns is < 2 or > 96 || Rows is < 2 or > 96 || !Enum.IsDefined(Pin) ||
            !float.IsFinite(Width) || Width <= 0 || !float.IsFinite(Length) || Length <= 0 ||
            !float.IsFinite(Density) || Density <= 0 ||
            !float.IsFinite(StretchCompliance) || StretchCompliance < 0 || !float.IsFinite(WindInfluence) || WindInfluence < 0 ||
            !float.IsFinite(BendCompliance) || BendCompliance < 0 || !float.IsFinite(Color.LengthSquared()))
            throw new ArgumentException("Cloth needs 2–96 particles per side, positive dimensions and density, and nonnegative compliances and wind influence.");
    }

#if !VULTURED_BROWSER
    public Cloth Create(Node node)
    {
        Validate();
        var (scale, rotation, position) = Physics.PhysicsAuthoring.Pose(node);
        var cloth = Cloth.Create(new ClothOptions
        {
            Width = Width * MathF.Abs(scale.X), Length = Length * MathF.Abs(scale.Z), Columns = Columns, Rows = Rows,
            Center = position, Rotation = rotation, Density = Density,
            StretchCompliance = StretchCompliance, BendCompliance = BendCompliance,
        });
        (cloth.WindInfluence, cloth.GlobalWind) = (WindInfluence, GlobalWind);
        if (Pin == ClothPin.FirstColumn)
            for (var row = 0; row < Rows; row++) cloth.Pin(cloth.ParticleAt(0, row));
        if (Pin == ClothPin.FirstRow)
            for (var column = 0; column < Columns; column++) cloth.Pin(cloth.ParticleAt(column, 0));
        if (Pin == ClothPin.Corners)
            foreach (var corner in new[] { (0, 0), (Columns - 1, 0), (0, Rows - 1), (Columns - 1, Rows - 1) })
                cloth.Pin(cloth.ParticleAt(corner.Item1, corner.Item2));
        return cloth;
    }
#endif
}

public sealed record SoftBodySettings
{
    public Vector3 Size { get; init; } = Vector3.One;
    public int Cells { get; init; } = 3;
    public float Density { get; init; } = 1000;
    public float EdgeCompliance { get; init; } = 8e-6f;
    public float VolumeCompliance { get; init; } = 1e-8f;
    public Vector4 Color { get; init; } = new(0.28f, 0.83f, 0.4f, 1);

    public void Validate()
    {
        if (Cells is < 1 or > 12 || !float.IsFinite(Size.LengthSquared()) || Size.X <= 0 || Size.Y <= 0 || Size.Z <= 0 ||
            !float.IsFinite(Density) || Density <= 0 ||
            !float.IsFinite(EdgeCompliance) || EdgeCompliance < 0 ||
            !float.IsFinite(VolumeCompliance) || VolumeCompliance < 0 || !float.IsFinite(Color.LengthSquared()))
            throw new ArgumentException("A soft body needs 1–12 cells, positive dimensions and density, and nonnegative compliances.");
    }

#if !VULTURED_BROWSER
    public SoftBody Create(Node node)
    {
        Validate();
        var (scale, rotation, position) = Physics.PhysicsAuthoring.Pose(node);
        var mesh = TetMesh.Box(Size * Vector3.Abs(scale), Cells);
        return SoftBody.Create(mesh, new SoftBodyOptions
        {
            Position = position, Rotation = rotation, Density = Density,
            EdgeCompliance = EdgeCompliance, VolumeCompliance = VolumeCompliance,
        });
    }
#endif

}
