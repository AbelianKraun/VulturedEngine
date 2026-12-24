using System.Numerics;
using System.Text.Json.Nodes;

namespace Vultured;

/// <summary>What moves a group of pieces: a rigid body on desktop, a simpler one in the browser.</summary>
internal interface IFragmentBody
{
    /// <summary>A script or the end of its world destroyed it.</summary>
    bool IsGone { get; }
    /// <summary>Whether the simulation moves it: false for a static or kinematic one.</summary>
    bool IsFree { get; }
    /// <summary>Kilograms of a free body.</summary>
    float Mass { get; }
    /// <summary>Of the body's node, without its scale and without the blend between steps.</summary>
    (Vector3 Position, Quaternion Rotation) Pose { get; }
    Vector3 Linear { get; }
    Vector3 Angular { get; }
    Vector3 VelocityAt(Vector3 point);
    void SetMotion(Vector3 linear, Vector3 angular);
    void Push(Vector3 impulse, Vector3 point);
    /// <summary>Collides with these pieces from now on instead of what it had.</summary>
    /// <param name="density">Kilograms per cubic metre.</param>
    void Take(Fragment fragment, float density);
    /// <summary>Goes back to the shapes it had before <see cref="Take"/>.</summary>
    void Restore();
}

/// <summary>Where the bodies of the pieces live.</summary>
internal interface IFragmentWorld
{
    /// <summary>The body of a node with a Breakable, or null. Its hits are reported to the scene from then on.</summary>
    IFragmentBody? BodyOf(Fragment whole);
    /// <summary>A free body for debris, whose node is in place.</summary>
    IFragmentBody Create(Fragment debris, float density);
    void Remove(Fragment debris);
}

/// <summary>Pieces that move as one: those at the node of a Breakable, or debris with a node of its own.</summary>
internal sealed class Fragment(Breakable owner, FractureGraph graph, List<int> pieces, Node node, Vector3 center, Vector3 scale)
{
    public Breakable Owner { get; } = owner;
    public FractureGraph Graph { get; } = graph;
    public FractureData Data => Graph.Data;
    /// <summary>The settings it broke with. Debris keeps them when the node it came from is gone.</summary>
    public BreakableSettings Settings { get; set; } = owner.Settings;
    public List<int> Pieces { get; set; } = pieces;
    public Node Node { get; } = node;
    /// <summary>The point of the mesh at the origin of <see cref="Node"/>.</summary>
    public Vector3 Center { get; } = center;
    /// <summary>From the mesh to the world.</summary>
    public Vector3 Scale { get; } = scale;
    public bool IsDebris => Node != Owner.Node;
    public IFragmentBody? Body { get; set; }
    /// <summary>The nodes that draw the pieces, by their number.</summary>
    public Dictionary<int, Node> Views { get; } = [];
    public float Age { get; set; }
    /// <summary>Seconds of the fade that are left, once it has begun, and how long it takes.</summary>
    public (float Left, float Whole)? Fade { get; set; }

    public (Vector3 Position, Quaternion Rotation) Pose => Body is { IsGone: false } body ? body.Pose
        : Matrix4x4.Decompose(Node.WorldMatrix, out _, out var rotation, out var position) ? (position, rotation) : (Node.WorldMatrix.Translation, Quaternion.Identity);

    /// <summary>A point of the mesh in the world.</summary>
    public Vector3 ToWorld(Vector3 point)
    {
        var (position, rotation) = Pose;
        return position + Vector3.Transform((point - Center) * Scale, rotation);
    }

    /// <summary>A point of the world in the mesh.</summary>
    public Vector3 ToMesh(Vector3 point)
    {
        var (position, rotation) = Pose;
        return Vector3.Transform(point - position, Quaternion.Conjugate(rotation)) / Scale + Center;
    }

    private (List<int> Pieces, MeshData Mesh)? _hulls;

    /// <summary>The hulls of all pieces as one mesh, in the space of the mesh they came from.</summary>
    public MeshData Hulls()
    {
        if (_hulls is { } known && known.Pieces == Pieces) return known.Mesh;
        var mesh = new MeshData();
        foreach (var piece in Pieces)
        {
            var first = (uint)mesh.Vertices.Count;
            mesh.Vertices.AddRange(Data.Pieces[piece].Hull.Vertices);
            foreach (var index in Data.Pieces[piece].Hull.Indices) mesh.Indices.Add(first + index);
        }
        _hulls = (Pieces, mesh);
        return mesh;
    }

    /// <summary>The volume of a piece in the world.</summary>
    public float VolumeOf(int piece) => Data.Pieces[piece].Volume * MathF.Abs(Scale.X * Scale.Y * Scale.Z);

    /// <summary>What a piece collides with, in the space of the body.</summary>
    public MeshData HullOf(int piece)
    {
        var (hull, scaled) = (Data.Pieces[piece].Hull, new MeshData());
        foreach (var vertex in hull.Vertices) scaled.Vertices.Add(vertex with { Position = (vertex.Position - Center) * Scale });
        scaled.Indices.AddRange(hull.Indices);
        return scaled;
    }

    /// <summary>The middle of the mass of some pieces, in the mesh.</summary>
    public static Vector3 MiddleOf(FractureData data, IReadOnlyList<int> pieces)
    {
        var (sum, volume) = (Vector3.Zero, 0f);
        foreach (var piece in pieces)
        {
            sum += data.Pieces[piece].Center * data.Pieces[piece].Volume;
            volume += data.Pieces[piece].Volume;
        }
        return volume > 0 ? sum / volume : Vector3.Zero;
    }

    public JsonObject WriteState()
    {
        var (position, rotation) = Pose;
        return new()
        {
            ["pieces"] = Breakable.Numbers(Pieces),
            ["position"] = ScriptValue.Write(ScriptFieldKind.Vector3, position),
            ["rotation"] = ScriptValue.Write(ScriptFieldKind.Rotation, rotation),
            ["linearVelocity"] = ScriptValue.Write(ScriptFieldKind.Vector3, Body?.Linear ?? default),
            ["angularVelocity"] = ScriptValue.Write(ScriptFieldKind.Vector3, Body?.Angular ?? default),
            ["age"] = Age,
        };
    }
}
