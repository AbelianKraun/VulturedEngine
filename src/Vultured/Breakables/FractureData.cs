using System.IO.Compression;
using System.Numerics;

namespace Vultured;

/// <summary>How <see cref="FractureData.Create"/> cuts a mesh.</summary>
public sealed record FractureSettings
{
    public const int MaxPieces = 512;

    /// <summary>How many points the mesh is cut around. A hollow or branching mesh gives some more pieces than that.</summary>
    public int Pieces { get; init; } = 24;
    /// <summary>The same mesh, settings and seed always give the same pieces.</summary>
    public int Seed { get; init; } = 1;
    /// <summary>
    /// How many groups the pieces are put in. The bonds inside a group hold longer (<see cref="BreakableSettings.ChunkStrength"/>),
    /// so the object first breaks into chunks. Zero groups nothing.
    /// </summary>
    public int Chunks { get; init; }
    /// <summary>How often a texture repeats per metre on the faces inside.</summary>
    public float InteriorTiling { get; init; } = 1;
    /// <summary>
    /// The scale of the object, so that the pieces of a stretched one are as compact as those of any other. Null cuts the
    /// mesh as it is; <c>App.Breakables.Fracture</c> and the editor take the scale of the node then.
    /// </summary>
    public Vector3? Scale { get; init; }

    /// <summary>These settings with the scale <paramref name="node"/> has now, when they name none.</summary>
    internal FractureSettings For(Node node)
    {
        if (Scale is not null) return this;
        Matrix4x4.Decompose(node.WorldMatrix, out var scale, out _, out _);
        return this with { Scale = Vector3.Abs(scale) };
    }

    internal string? Problem =>
        Pieces is < 2 or > MaxPieces ? $"A mesh breaks into 2 to {MaxPieces} pieces."
        : Chunks < 0 || Chunks > Pieces ? "There are as many chunks as pieces at most."
        : !(InteriorTiling > 0) || !float.IsFinite(InteriorTiling) ? "The tiling of the faces inside must be positive."
        : Scale is { } scale && !(Vector3.Min(scale, new(float.MaxValue)) is { X: > 0, Y: > 0, Z: > 0 }) ? "The scale to cut for must be positive on every axis." : null;
}

/// <summary>One piece of a <see cref="FractureData"/>, in the space of the mesh it was cut from.</summary>
public sealed class FracturePiece
{
    internal FracturePiece(MeshData outside, MeshData inside, MeshData hull, Vector3 center, float volume, int chunk)
    {
        (Outside, Inside, Hull, Center, Volume, Chunk) = (outside, inside, hull, center, volume, chunk);
        (Min, Max) = (new(float.PositiveInfinity), new(float.NegativeInfinity));
        foreach (var vertex in Outside.Vertices.Concat(Inside.Vertices)) (Min, Max) = (Vector3.Min(Min, vertex.Position), Vector3.Max(Max, vertex.Position));
    }

    /// <summary>What it has of the mesh's own surface; empty for a piece from the middle.</summary>
    public MeshData Outside { get; }
    /// <summary>The faces the cuts made.</summary>
    public MeshData Inside { get; }
    /// <summary>What it collides with.</summary>
    public MeshData Hull { get; }
    /// <summary>The centre of its volume.</summary>
    public Vector3 Center { get; }
    public float Volume { get; }
    /// <summary>The group it is in; 0 when the pieces are not grouped.</summary>
    public int Chunk { get; }
    public Vector3 Min { get; }
    public Vector3 Max { get; }

    private Mesh? _outside, _inside;

    // The renderer gives these a device when a frame draws them, and takes it back when none does.
    internal Mesh? OutsideMesh => _outside ??= Draw(Outside);
    internal Mesh? InsideMesh => _inside ??= Draw(Inside);

    private static Mesh? Draw(MeshData data) => data.Indices.Count == 0 ? null
        : Mesh.CreateHosted(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(data.Vertices), System.Runtime.InteropServices.CollectionsMarshal.AsSpan(data.Indices), MeshUsage.Static);
}

/// <summary>What holds two pieces together: the face they share.</summary>
public readonly record struct FractureBond(int A, int B, Vector3 Center, float Area);

/// <summary>
/// A mesh cut into pieces ahead of time, with the bonds between them, for the Breakable component. The editor saves it as
/// a <c>.fracture</c> asset beside the model; a script makes one with <see cref="Create"/> or <c>App.Breakables.Fracture</c>.
/// </summary>
public sealed class FractureData
{
    public const string Extension = ".fracture";
    private const uint FileMark = 0x43415246; // "FRAC"
    private const int Format = 1;

    internal FractureData(FractureSettings settings, string? source, bool closed, FracturePiece[] pieces, FractureBond[] bonds)
    {
        (Settings, Source, IsClosed, Pieces, Bonds) = (settings, source, closed, pieces, bonds);
        (Min, Max) = pieces.Aggregate((new Vector3(float.PositiveInfinity), new Vector3(float.NegativeInfinity)),
            static (box, piece) => (Vector3.Min(box.Item1, piece.Min), Vector3.Max(box.Item2, piece.Max)));
        Volume = pieces.Sum(static piece => piece.Volume);
        Chunks = pieces.Max(static piece => piece.Chunk) + 1;
    }

    public FractureSettings Settings { get; }
    /// <summary>The key of the mesh it was cut from, when it had one.</summary>
    public string? Source { get; }
    /// <summary>Whether the mesh enclosed a volume. The faces inside of an open one may have holes.</summary>
    public bool IsClosed { get; }
    public IReadOnlyList<FracturePiece> Pieces { get; }
    public IReadOnlyList<FractureBond> Bonds { get; }
    public int Chunks { get; }
    public Vector3 Min { get; }
    public Vector3 Max { get; }
    /// <summary>Of all pieces, in cubic metres of the mesh's own space.</summary>
    public float Volume { get; }

    /// <summary>
    /// Cuts <paramref name="mesh"/> into Voronoi cells. It works best on a closed mesh; one of several closed parts, or a
    /// hollow one, works too. Takes from milliseconds to a second, so do it ahead of time.
    /// </summary>
    /// <param name="source">The key of the mesh, kept in <see cref="Source"/>.</param>
    /// <exception cref="ArgumentException">The settings are out of range, or the mesh has no volume to cut.</exception>
    public static FractureData Create(MeshData mesh, FractureSettings? settings = null, string? source = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        settings ??= new();
        if (settings.Problem is { } problem) throw new ArgumentException(problem, nameof(settings));
        return settings.Scale is { } scale && scale != Vector3.One
            ? new MeshFracture(Scaled(mesh, scale), settings).Run(source).Unscaled(scale)
            : new MeshFracture(mesh, settings).Run(source);
    }

    private FractureData Unscaled(Vector3 by)
    {
        var back = Vector3.One / by;
        var share = back.X * back.Y * back.Z;
        return new(Settings, Source, IsClosed,
            [.. Pieces.Select(piece => new FracturePiece(Scaled(piece.Outside, back), Scaled(piece.Inside, back), Scaled(piece.Hull, back), piece.Center * back, piece.Volume * share, piece.Chunk))],
            [.. Bonds.Select(bond => bond with { Center = bond.Center * back })]);
    }

    private static MeshData Scaled(MeshData mesh, Vector3 by)
    {
        var scaled = new MeshData();
        scaled.Indices.AddRange(mesh.Indices);
        foreach (var vertex in mesh.Vertices)
        {
            var tangent = new Vector3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z) * by;
            scaled.Vertices.Add(vertex with
            {
                Position = vertex.Position * by, Normal = Unit(vertex.Normal / by), Tangent = new(Unit(tangent), vertex.Tangent.W),
            });
        }
        return scaled;

        static Vector3 Unit(Vector3 value) => value.LengthSquared() > 0 ? Vector3.Normalize(value) : value;
    }

    public byte[] ToBytes()
    {
        using var stream = new MemoryStream();
        Write(stream);
        return stream.ToArray();
    }

    public void Write(Stream stream)
    {
        using (var mark = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            mark.Write(FileMark);
            mark.Write(Format);
        }
        using var packed = new DeflateStream(stream, CompressionLevel.Optimal, leaveOpen: true);
        using var writer = new BinaryWriter(packed);
        writer.Write(Settings.Pieces);
        writer.Write(Settings.Seed);
        writer.Write(Settings.Chunks);
        writer.Write(Settings.InteriorTiling);
        Write(writer, Settings.Scale ?? default);
        writer.Write(Source ?? "");
        writer.Write(IsClosed);
        writer.Write(Pieces.Count);
        foreach (var piece in Pieces)
        {
            Write(writer, piece.Center);
            writer.Write(piece.Volume);
            writer.Write(piece.Chunk);
            Write(writer, piece.Outside);
            Write(writer, piece.Inside);
            Write(writer, piece.Hull);
        }
        writer.Write(Bonds.Count);
        foreach (var bond in Bonds)
        {
            writer.Write(bond.A);
            writer.Write(bond.B);
            Write(writer, bond.Center);
            writer.Write(bond.Area);
        }
    }

    /// <exception cref="InvalidDataException">The stream does not hold a fracture, or it is damaged.</exception>
    public static FractureData Read(Stream stream)
    {
        try
        {
            using (var mark = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                if (mark.ReadUInt32() != FileMark) throw new InvalidDataException("This is not a fracture.");
                if (mark.ReadInt32() is var format && format != Format) throw new InvalidDataException($"The fracture has the format {format}; this Vultured reads {Format}. Fracture the mesh again.");
            }
            using var packed = new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: true);
            using var reader = new BinaryReader(packed);
            var settings = new FractureSettings { Pieces = reader.ReadInt32(), Seed = reader.ReadInt32(), Chunks = reader.ReadInt32(), InteriorTiling = reader.ReadSingle() };
            if (Point() is var scale && scale != default) settings = settings with { Scale = scale };
            var source = reader.ReadString();
            var closed = reader.ReadBoolean();
            var pieces = new FracturePiece[Count(1 << 16)];
            if (pieces.Length == 0) throw new InvalidDataException("The fracture has no pieces.");
            for (var index = 0; index < pieces.Length; index++)
            {
                var (center, volume, chunk) = (Point(), reader.ReadSingle(), reader.ReadInt32());
                pieces[index] = new(Mesh(), Mesh(), Mesh(), center, volume, chunk >= 0 && chunk < pieces.Length ? chunk : throw Damaged());
            }
            var bonds = new FractureBond[Count(1 << 20)];
            for (var index = 0; index < bonds.Length; index++)
            {
                var (a, b) = (reader.ReadInt32(), reader.ReadInt32());
                if (a < 0 || b < 0 || a >= pieces.Length || b >= pieces.Length || a == b) throw Damaged();
                bonds[index] = new(a, b, Point(), reader.ReadSingle());
            }
            return new(settings, source.Length == 0 ? null : source, closed, pieces, bonds);

            int Count(int most) => reader.ReadInt32() is var count && count >= 0 && count <= most ? count : throw Damaged();
            Vector3 Point() => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

            MeshData Mesh()
            {
                var mesh = new MeshData();
                var vertices = Count(1 << 24);
                for (var index = 0; index < vertices; index++)
                    mesh.Vertices.Add(new Vertex(Point(), Point(), new(reader.ReadSingle(), reader.ReadSingle()), new(Point(), reader.ReadSingle()))
                    {
                        Color = new Vector4(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte()) / 255,
                    });
                var indices = Count(1 << 26);
                for (var index = 0; index < indices; index++)
                    mesh.Indices.Add(reader.ReadUInt32() is var corner && corner < vertices ? corner : throw Damaged());
                return mesh;
            }
        }
        catch (EndOfStreamException) { throw Damaged(); }

        static InvalidDataException Damaged() => new("The fracture is damaged.");
    }

    private static void Write(BinaryWriter writer, Vector3 value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }

    private static void Write(BinaryWriter writer, MeshData mesh)
    {
        writer.Write(mesh.Vertices.Count);
        foreach (var vertex in mesh.Vertices)
        {
            Write(writer, vertex.Position);
            Write(writer, vertex.Normal);
            writer.Write(vertex.TexCoord.X);
            writer.Write(vertex.TexCoord.Y);
            Write(writer, new Vector3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z));
            writer.Write(vertex.Tangent.W);
            var color = vertex.Color * 255 + new Vector4(0.5f);
            for (var channel = 0; channel < 4; channel++) writer.Write((byte)color[channel]);
        }
        writer.Write(mesh.Indices.Count);
        foreach (var index in mesh.Indices) writer.Write(index);
    }
}
