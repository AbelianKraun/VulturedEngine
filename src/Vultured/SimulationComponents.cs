using System.Numerics;
#if !VULTURED_BROWSER
using Vultured.Physics.Soft;

#endif
namespace Vultured;

public sealed record RiverSettings
{
    public string? FlowMap { get; init; }
    public string? NormalMap { get; init; }
    public float FlowRate { get; init; } = 0.8f;
    public float FlowDistance { get; init; } = 0.42f;
    public float NormalTiling { get; init; } = 8;
    public Vector3 DeepColor { get; init; } = new(0.018f, 0.13f, 0.17f);
    public Vector3 Absorption { get; init; } = new(0.46f, 0.15f, 0.075f);

#if !VULTURED_BROWSER
    /// <summary>Creates a river from the node's mesh, or a unit plane, transformed to world space.</summary>
    public WaterBody Create(Node node, MeshData? source = null, Texture? flowMap = null, Texture? normalMap = null)
    {
        if (!float.IsFinite(FlowRate) || FlowRate < 0 || !float.IsFinite(FlowDistance) || FlowDistance < 0 ||
            !float.IsFinite(NormalTiling) || NormalTiling <= 0 ||
            !float.IsFinite(DeepColor.LengthSquared()) || !float.IsFinite(Absorption.LengthSquared()) ||
            Vector3.Min(DeepColor, Vector3.Zero) != Vector3.Zero || Vector3.Min(Absorption, Vector3.Zero) != Vector3.Zero)
            throw new ArgumentException("River color, absorption and flow values must be finite and nonnegative. Tiling must be positive.");

        source ??= MeshData.Plane();
        var world = node.WorldMatrix;
        if (!Matrix4x4.Invert(world, out var inverse)) throw new ArgumentException("A river requires a nonzero transform.");
        var normalMatrix = Matrix4x4.Transpose(inverse);
        var mesh = new MeshData();
        var mirrored = world.GetDeterminant() < 0;
        foreach (var vertex in source.Vertices)
        {
            var tangent = Vector3.Normalize(Vector3.TransformNormal(new Vector3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z), world));
            mesh.Vertices.Add(vertex with
            {
                Position = Vector3.Transform(vertex.Position, world),
                Normal = Vector3.Normalize(Vector3.TransformNormal(vertex.Normal, normalMatrix)),
                Tangent = new Vector4(tangent, mirrored ? -vertex.Tangent.W : vertex.Tangent.W),
            });
        }
        mesh.Indices.AddRange(source.Indices);
        if (mirrored)
            for (var index = 0; index + 2 < mesh.Indices.Count; index += 3)
                (mesh.Indices[index + 1], mesh.Indices[index + 2]) = (mesh.Indices[index + 2], mesh.Indices[index + 1]);
        var river = WaterBody.CreateRiver(mesh, flowMap, normalMap);
        river.FlowRate = FlowRate;
        river.FlowDistance = FlowDistance;
        river.NormalTiling = NormalTiling;
        river.DeepColor = DeepColor;
        river.Absorption = Absorption;
        return river;
    }
#endif
}

public sealed record RippleSettings
{
    public string? RiverNode { get; init; }
    public float Interval { get; init; } = 1;
    public float Radius { get; init; } = 0.5f;
    public float Strength { get; init; } = 2;

    public void Validate()
    {
        if (!float.IsFinite(Interval) || Interval < 0.05f || !float.IsFinite(Radius) || Radius <= 0 || !float.IsFinite(Strength))
            throw new ArgumentException("A ripple requires a finite strength, positive radius, and an interval of at least 0.05 seconds.");
    }

#if !VULTURED_BROWSER
    public void Emit(Node node, WaterBody river) => river.AddImpulse(node.WorldMatrix.Translation, Radius, Strength);
#endif
}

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

    public void Validate()
    {
        if (Columns is < 2 or > 96 || Rows is < 2 or > 96 || !Enum.IsDefined(Pin) ||
            !float.IsFinite(Width) || Width <= 0 || !float.IsFinite(Length) || Length <= 0 ||
            !float.IsFinite(Density) || Density <= 0 ||
            !float.IsFinite(StretchCompliance) || StretchCompliance < 0 ||
            !float.IsFinite(BendCompliance) || BendCompliance < 0 || !float.IsFinite(Color.LengthSquared()))
            throw new ArgumentException("Cloth needs 2–96 particles per side, positive dimensions and density, and nonnegative compliances.");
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
