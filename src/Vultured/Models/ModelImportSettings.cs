using System.Numerics;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>The length one unit of a model file stands for.</summary>
public enum ModelUnit { Meters, Centimeters, Millimeters, Inches, Feet }

/// <summary>An axis of a model file.</summary>
public enum ModelAxis { PositiveX, NegativeX, PositiveY, NegativeY, PositiveZ, NegativeZ }

public enum ModelHierarchyMode
{
    /// <summary>One node per node of the file.</summary>
    Keep,
    /// <summary>One node with a part per material. Skinned, animated and morphed models keep their nodes.</summary>
    Merge,
}

public enum ModelVectors
{
    /// <summary>The file's own, calculated only where it has none.</summary>
    Import,
    Calculate,
}

public enum ModelMaterials
{
    /// <summary>The materials of the file.</summary>
    Import,
    /// <summary>A project material with the name of the file's material, or the file's own where there is none.</summary>
    UseExisting,
    /// <summary>The default material, for models that get theirs in the scene.</summary>
    None,
}

/// <summary>The shape of the colliders a model gets. <see cref="ConvexPieces"/> splits each mesh into convex hulls.</summary>
public enum ModelCollider { None, Box, Convex, Mesh, ConvexPieces }

/// <summary>A clip an imported model has: a whole animation of the file, or a range of one.</summary>
/// <param name="Source">The animation's name in the file. Null is the clip's own name.</param>
/// <param name="End">In seconds; 0 is the end of the animation.</param>
/// <param name="RootMotion">An Animator that starts with this clip moves its node with the root bone.</param>
/// <param name="RootMotionVertical">The root motion includes up and down.</param>
public sealed record ModelClip(string Name, string? Source = null, float Start = 0, float End = 0, bool Loop = true,
    bool RootMotion = false, bool RootMotionVertical = false);

/// <summary>How a glTF or OBJ file becomes a model asset. The defaults keep the file as it is.</summary>
public sealed record ModelImportSettings
{
    /// <summary>What a file imported without settings gets: levels of detail, and the rest as the file has it.</summary>
    public static ModelImportSettings ForNewFiles { get; } = new() { LodLevels = 3 };

    /// <summary>Multiplies the size, after <see cref="Unit"/>.</summary>
    public float Scale { get; init; } = 1;
    public ModelUnit Unit { get; init; }
    /// <summary>The axis that points up in the file. It becomes +Y.</summary>
    public ModelAxis Up { get; init; } = ModelAxis.PositiveY;
    /// <summary>The axis the model faces along in the file. It becomes +Z.</summary>
    public ModelAxis Forward { get; init; } = ModelAxis.PositiveZ;
    public ModelHierarchyMode Hierarchy { get; init; }

    public ModelVectors Normals { get; init; }
    /// <summary>Calculated normals stay smooth across edges up to this many degrees.</summary>
    public float SmoothingAngle { get; init; } = 60;
    /// <summary>Calculated normals always get calculated tangents.</summary>
    public ModelVectors Tangents { get; init; }
    /// <summary>Joins vertices that hold the same data.</summary>
    public bool Weld { get; init; }
    /// <summary>Orders triangles and vertices for the GPU's caches.</summary>
    public bool OptimizeOrder { get; init; }
    /// <summary>Unwraps the second UV set, which the lightmap baker uses, instead of taking the file's.</summary>
    public bool GenerateLightmapUvs { get; init; }

    /// <summary>The most simplified levels made of each mesh, for the renderer to draw it from afar. 0 makes none.</summary>
    public int LodLevels { get; init; }
    /// <summary>The share of its triangles that each level keeps of the one before it.</summary>
    public float LodReduction { get; init; } = 0.5f;
    /// <summary>The furthest a level's surface may be from the full mesh, as a share of the mesh's size. No further levels are made past it.</summary>
    public float LodMaxDeviation { get; init; } = 0.02f;

    public bool ImportAnimations { get; init; } = true;
    /// <summary>The clips to import. Null imports every animation of the file.</summary>
    public ModelClip[]? Clips { get; init; }
    /// <summary>The bone whose motion is the root motion. Null is the topmost joint of the first skin.</summary>
    public string? RootBone { get; init; }

    public ModelMaterials Materials { get; init; }
    /// <summary>Project materials by the name of the file's material they replace.</summary>
    public Dictionary<string, string>? MaterialRemap { get; init; }

    /// <summary>The collider each mesh node gets when the model is added to a scene.</summary>
    public ModelCollider Collider { get; init; }
    /// <summary>
    /// The model gets one Body, on its root, and each mesh node a Colliders component that joins it. Otherwise each mesh node
    /// gets a Body of its own.
    /// </summary>
    public bool OneBody { get; init; }
    public bool ImportCameras { get; init; }
    public bool ImportLights { get; init; }

    internal MeshLodSettings Lods => new() { Levels = LodLevels, Reduction = LodReduction, MaxDeviation = LodMaxDeviation };

    /// <summary>Meters per unit of the file.</summary>
    [JsonIgnore]
    public float Factor => Scale * Unit switch
    {
        ModelUnit.Centimeters => 0.01f,
        ModelUnit.Millimeters => 0.001f,
        ModelUnit.Inches => 0.0254f,
        ModelUnit.Feet => 0.3048f,
        _ => 1,
    };

    /// <summary>Turns the file's axes to the engine's: +Y up, +Z forward.</summary>
    internal Quaternion Rotation
    {
        get
        {
            var (up, forward) = (Direction(Up), Direction(Forward));
            var right = Vector3.Cross(up, forward);
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new(
                right.X, up.X, forward.X, 0,
                right.Y, up.Y, forward.Y, 0,
                right.Z, up.Z, forward.Z, 0,
                0, 0, 0, 1)));
        }
    }

    internal static Vector3 Direction(ModelAxis axis) => axis switch
    {
        ModelAxis.PositiveX => Vector3.UnitX,
        ModelAxis.NegativeX => -Vector3.UnitX,
        ModelAxis.PositiveY => Vector3.UnitY,
        ModelAxis.NegativeY => -Vector3.UnitY,
        ModelAxis.PositiveZ => Vector3.UnitZ,
        _ => -Vector3.UnitZ,
    };

    /// <exception cref="ArgumentException">A value is outside its range.</exception>
    public void Validate()
    {
        if (!float.IsFinite(Scale) || Scale is < 1e-6f or > 1e6f) throw new ArgumentException("The model scale must be between 0.000001 and 1000000.");
        if (!Enum.IsDefined(Unit) || !Enum.IsDefined(Up) || !Enum.IsDefined(Forward) || !Enum.IsDefined(Hierarchy) || !Enum.IsDefined(Normals)
            || !Enum.IsDefined(Tangents) || !Enum.IsDefined(Materials) || !Enum.IsDefined(Collider))
            throw new ArgumentException("Choose a listed value for each model import setting.");
        if (Vector3.Cross(Direction(Up), Direction(Forward)) == Vector3.Zero)
            throw new ArgumentException("The up and forward axes of a model must be different axes.");
        if (!float.IsFinite(SmoothingAngle) || SmoothingAngle is < 0 or > 180) throw new ArgumentException("The smoothing angle must be between 0 and 180 degrees.");
        Lods.Validate();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var clip in Clips ?? [])
        {
            if (clip is null || string.IsNullOrWhiteSpace(clip.Name)) throw new ArgumentException("Every clip needs a name.");
            if (!names.Add(clip.Name)) throw new ArgumentException($"Two clips are named '{clip.Name}'.");
            if (!float.IsFinite(clip.Start) || !float.IsFinite(clip.End) || clip.Start < 0 || clip.End != 0 && clip.End <= clip.Start)
                throw new ArgumentException($"The clip '{clip.Name}' must start at 0 seconds or later and end after its start.");
        }
        foreach (var (name, asset) in MaterialRemap ?? [])
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(asset)) throw new ArgumentException("A material remap needs a name and a material asset.");
    }
}

public enum ModelNoteKind { Info, Warning }

/// <summary>Something an importer did not take over as the file has it.</summary>
public sealed record ModelNote(ModelNoteKind Kind, string Message);

/// <summary>A <c>glb:&lt;asset&gt;#&lt;path&gt;</c> mesh or material key, with <c>~&lt;variant&gt;</c> after a material's path to pick one of the model's variants.</summary>
public readonly record struct ModelPartKey(string Asset, string Path, string? Variant = null)
{
    private const string Prefix = "glb:";

    public static bool TryParse(string? key, out ModelPartKey part)
    {
        part = default;
        if (key is null || !key.StartsWith(Prefix, StringComparison.Ordinal) || key.IndexOf('#') is var hash && hash <= Prefix.Length) return false;
        var variant = key.IndexOf('~', hash);
        part = new(key[Prefix.Length..hash], variant < 0 ? key[(hash + 1)..] : key[(hash + 1)..variant], variant < 0 ? null : key[(variant + 1)..]);
        return true;
    }

    public override string ToString() => $"{Prefix}{Asset}#{Path}{(Variant is null ? "" : "~" + Variant)}";
}
