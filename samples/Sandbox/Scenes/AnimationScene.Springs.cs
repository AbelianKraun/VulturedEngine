using System.Numerics;
using Vultured;
using Vultured.Physics;
using Silk.NET.Input;

internal sealed partial class AnimationScene
{
    private static readonly Vector3 Caped = new(0, 0.02f, -1.25f);
    private Node _hero = null!;
    private HeroScript _heroScript = null!;

    /// <summary>
    /// A mannequin with a cape and a ponytail that no clip moves. Authored spring bones swing them behind its sprints and
    /// stops, and colliders on the body's bones keep them out of its back and legs.
    /// </summary>
    private ImportedModel AddSpringStation()
    {
        var data = StrollerClips.Create(HeroRig.Create(new(0.93f, 0.87f, 0.78f, 1), new(0.75f, 0.07f, 0.1f, 1), new(0.16f, 0.07f, 0.03f, 1)));
        var model = Own(Model.Create(Device, Renderer, data));
        _hero = Scene.Root.Add(ModelHierarchy.CreateHierarchy(data, "hero"));
        _hero.Name = "Caped runner";
        _hero.Transform.Scale = new(StrollerScript.Size);
        _hero.Components = new()
        {
            Animator = new AnimatorSettings
            {
                Asset = "hero",
                BlendSpace = "Locomotion",
                BlendSpaces =
                [
                    new()
                    {
                        Name = "Locomotion",
                        ParameterX = "speed",
                        Points = [new() { Clip = "Idle" }, new() { Clip = "Stroll", X = StrollerClips.WalkSpeed }, new() { Clip = "Run", X = StrollerClips.RunSpeed }],
                    },
                ],
                RootMotion = RootMotionMode.Node,
            },
            SpringBones = new SpringBonesSettings
            {
                Chains =
                [
                    // The cape is held at the shoulders and loose at the hem.
                    new() { Root = "Cape*", Stiffness = 1.1f, StiffnessCurve = [new(0, 1.4f), new(1, 0.7f)], Damping = 0.6f, Drag = 1.6f, Gravity = 6, MoveInertia = 0.7f, MaxAngle = 40, Radius = 0.03f },
                    new() { Root = "Ponytail*", Stiffness = 1.6f, Damping = 0.25f, Drag = 0.8f, Gravity = 4, Radius = 0.03f, RadiusCurve = [new(0, 1.3f), new(1, 0.5f)] },
                ],
                Colliders =
                [
                    new() { Bone = "Head", Offset = new(0, 0.12f, 0), Radius = 0.14f },
                    new() { Bone = "Chest", Shape = SpringColliderShape.Capsule, Offset = new(-0.2f, 0.07f, 0), EndOffset = new(0.2f, 0.07f, 0), Radius = 0.15f },
                    new() { Bone = "Pelvis", Shape = SpringColliderShape.Capsule, EndBone = "Chest", Radius = 0.17f },
                    .. Limb("UpperLeg.L", "LowerLeg.L", 0.12f), .. Limb("UpperLeg.R", "LowerLeg.R", 0.12f),
                    .. Shin("LowerLeg.L"), .. Shin("LowerLeg.R"),
                    .. Limb("UpperArm.L", "LowerArm.L", 0.085f), .. Limb("UpperArm.R", "LowerArm.R", 0.085f),
                ],
                Ground = true,
            },
        };
        DressMannequin(_hero, model);
        return data;

        static SpringColliderSettings[] Limb(string from, string to, float radius) =>
            [new() { Bone = from, EndBone = to, Shape = SpringColliderShape.Capsule, Radius = radius }];

        static SpringColliderSettings[] Shin(string bone) =>
            [new() { Bone = bone, Shape = SpringColliderShape.Capsule, EndOffset = new(0, -0.42f, 0), Radius = 0.1f }];
    }

    private void AddHeroScript() => _heroScript = _runtime!.App.AddBehaviour<HeroScript>(_hero, script => script.Center = Caped);

    private void DrawSpringLabels() =>
        DrawWorldLabel($"Spring bones: {_heroScript.Swinging} bones, {(_heroScript.Windy ? "in the wind" : "still air")}", _hero.Transform.Position + new Vector3(0, 3.5f, 0));
}

/// <summary>
/// Example of spring bones from a script. The scene authors the chains; this sprints up and down the path, and stops and
/// turns at the ends, so that they swing. B blows
/// a wind at them, and J jumps back a metre with a <see cref="SpringBones.Reset"/>, so the cape does not fly after the jump.
/// </summary>
internal sealed class HeroScript : KeyScript
{
    private const float Reach = 2.6f;
    private const float Rest = 0.9f;

    private Animator _animator = null!;
    private SpringBones _springs = null!;
    private Node _hem = null!;
    private float _side = 1;
    private float _resting;
    private float _report;

    public Vector3 Center;

    /// <summary>The wind that B blows, in m/s.</summary>
    public Vector3 Gale = new(9, 1, 5);

    public int Swinging => _springs.Bones.Count;
    public bool Windy => _springs.Settings.Wind != default;

    public override void Start()
    {
        _animator = App.GetAnimator(Node)!;
        _springs = App.GetSpringBones(Node)!;
        _hem = Node.Find("Cape.2.4")!;
        Node.Transform.Position = Center - new Vector3(Reach, 0, 0);
        Node.Transform.Rotation = Facing;
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.P)) _animator.Playing = !_animator.Playing;
        if (Pressed(Key.B))
        {
            _springs.Settings = _springs.Settings with { Wind = Windy ? default : Gale };
            _report = 1;
        }
        if (Pressed(Key.J))
        {
            Node.Transform.Position -= new Vector3(_side, 0, 0);
            _springs.Reset();
        }
        if (!_animator.Playing) return;
        if (_resting > 0) _resting -= time.Delta;
        else if ((Node.Transform.Position.X - Center.X) * _side > Reach) (_side, _resting) = (-_side, Rest);
        _animator.SetFloat("speed", float.Lerp(_animator.GetFloat("speed"), _resting > 0 ? 0 : 2.4f, 1 - MathF.Exp(-time.Delta * 8)));
        // It stands for a moment, turns, and is off again. The clips move it, so it is put back on the line of the path.
        if (_resting < Rest / 2) Node.Transform.Rotation = Quaternion.Slerp(Node.Transform.Rotation, Facing, 1 - MathF.Exp(-time.Delta * 9));
        var at = Node.Transform.Position;
        Node.Transform.Position = at with { Z = float.Lerp(at.Z, Center.Z, 1 - MathF.Exp(-time.Delta * 3)) };
    }

    // Short of a half turn, so that it always turns with its face to the camera.
    private Quaternion Facing => Quaternion.CreateFromAxisAngle(Vector3.UnitY, _side * MathF.PI * 0.49f);

    /// <summary>The chains have swung by now, so this reads the pose that is drawn.</summary>
    public override void LateUpdate(Time time)
    {
        if (_report <= 0 || (_report -= time.Delta) > 0) return;
        var from = _hem.Parent!.Parent!.WorldMatrix.Translation;
        var hang = Vector3.Normalize(_hem.WorldMatrix.Translation - from);
        Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"Animation demo: wind {_springs.Wind.Length():0} m/s, the cape hangs {MathF.Acos(Math.Clamp(-hang.Y, -1, 1)) * 180 / MathF.PI:0} degrees off the vertical"));
    }
}

/// <summary>The physics mannequin with a cape of five chains and a ponytail, skinned to bones that no clip moves.</summary>
internal static class HeroRig
{
    private const int Columns = 5, Bones = 5;

    public static ImportedModel Create(Vector4 armor, Vector4 cloth, Vector4 hair)
    {
        var model = RagdollHumanoid.Create(armor);
        var nodes = model.Nodes.ToList();
        var skin = model.Skins[0];
        var joints = skin.Joints.ToList();
        var binds = skin.InverseBindMatrices.ToList();

        var chains = new ushort[Columns][];
        for (var column = 0; column < Columns; column++)
            chains[column] = Chain($"Cape.{column}", "Chest", [.. Enumerable.Range(0, Bones).Select(bone => Cape(column / (Columns - 1f), bone / (float)Bones))]);
        Vector3[] strand = [new(0, 1.9f, -0.12f), new(0, 1.87f, -0.22f), new(0, 1.77f, -0.28f), new(0, 1.65f, -0.3f), new(0, 1.53f, -0.31f), new(0, 1.4f, -0.31f)];
        var tail = Chain("Ponytail", "Head", strand[..^1]);

        var parts = model.Meshes[0].Primitives.ToList();
        parts.Add(new(CapeMesh(chains), model.Materials.Count));
        parts.Add(new(Strand(strand, tail), model.Materials.Count + 1));
        return model with
        {
            Nodes = nodes,
            Meshes = [model.Meshes[0] with { Primitives = parts }],
            Materials = [.. model.Materials, model.Materials[0] with { Name = "Cape", BaseColor = cloth, Metallic = 0, Roughness = 0.8f },
                model.Materials[0] with { Name = "Hair", BaseColor = hair, Metallic = 0, Roughness = 0.5f }],
            Skins = [skin with { Joints = [.. joints], InverseBindMatrices = [.. binds] }],
        };

        ushort[] Chain(string name, string parentName, Vector3[] heads)
        {
            var parent = nodes.FindIndex(node => node.Name == parentName);
            Matrix4x4.Invert(binds[joints.IndexOf(parent)], out var bind);
            var above = bind.Translation;
            var made = new ushort[heads.Length];
            for (var index = 0; index < heads.Length; index++)
            {
                nodes[parent] = nodes[parent] with { Children = [.. nodes[parent].Children, nodes.Count] };
                nodes.Add(new($"{name}.{index}", heads[index] - above, Quaternion.Identity, Vector3.One, parent, [], -1, -1));
                made[index] = (ushort)joints.Count;
                parent = nodes.Count - 1;
                joints.Add(parent);
                binds.Add(Matrix4x4.CreateTranslation(-heads[index]));
                above = heads[index];
            }
            return made;
        }
    }

    /// <summary>The cape at rest: <paramref name="across"/> from shoulder to shoulder and <paramref name="down"/> to the hem.</summary>
    private static Vector3 Cape(float across, float down)
    {
        var side = 2 * across - 1;
        return new(side * float.Lerp(0.24f, 0.4f, down), float.Lerp(1.62f, 0.5f, down), -float.Lerp(0.2f, 0.34f, down) + 0.09f * side * side);
    }

    private static MeshData CapeMesh(ushort[][] chains)
    {
        const int across = 24, down = 30;
        var mesh = new MeshData();
        foreach (var front in new[] { false, true })
        {
            var first = (uint)mesh.Vertices.Count;
            for (var row = 0; row <= down; row++)
                for (var column = 0; column <= across; column++)
                {
                    var (u, v) = (column / (float)across, row / (float)down);
                    var at = Cape(u, v);
                    var right = Vector3.Normalize(Cape(u + 0.01f, v) - Cape(u - 0.01f, v));
                    var back = Vector3.Normalize(Vector3.Cross(right, Cape(u, v + 0.01f) - Cape(u, v - 0.01f)));
                    if (back.Z > 0) back = -back;
                    mesh.Vertices.Add(new(at + back * (front ? -0.006f : 0.006f), front ? -back : back, new(u, v), new(right, 1)));
                    var (left, blend) = Split(u * (Columns - 1), Columns - 1);
                    var (above, bend) = Joint(v);
                    mesh.SkinWeights.Add(new(chains[left][above], chains[left][Math.Min(above + 1, Bones - 1)], chains[left + 1][above], chains[left + 1][Math.Min(above + 1, Bones - 1)],
                        new((1 - blend) * (1 - bend), (1 - blend) * bend, blend * (1 - bend), blend * bend)));
                }
            for (uint row = 0; row < down; row++)
                for (uint column = 0; column < across; column++)
                {
                    var a = first + row * (across + 1) + column;
                    var (b, c, d) = (a + 1, a + across + 1, a + across + 2);
                    // From behind, +X is on the left.
                    mesh.Indices.AddRange(front ? [a, c, b, b, c, d] : [a, b, c, b, d, c]);
                }
        }
        return mesh;
    }

    private static MeshData Strand(Vector3[] line, ushort[] bones)
    {
        const int sides = 12, rings = 25;
        var mesh = new MeshData();
        for (var ring = 0; ring <= rings; ring++)
        {
            var v = ring / (float)rings;
            var (from, blend) = Split(v * (line.Length - 1), line.Length - 1);
            var center = Vector3.Lerp(line[from], line[from + 1], blend);
            var along = Vector3.Normalize(line[from + 1] - line[from]);
            var radius = 0.055f * MathF.Sqrt(MathF.Min(1, v * 8 + 0.15f)) * MathF.Sqrt(MathF.Max(0, 1 - v * v));
            var (above, bend) = Joint(v);
            for (var side = 0; side <= sides; side++)
            {
                var (sin, cos) = MathF.SinCos(side * MathF.Tau / sides);
                var normal = Vector3.UnitX * cos + Vector3.Cross(along, Vector3.UnitX) * sin;
                mesh.Vertices.Add(new(center + normal * radius, normal, new(side / (float)sides, v), new(along, 1)));
                mesh.SkinWeights.Add(new(bones[above], bones[Math.Min(above + 1, Bones - 1)], 0, 0, new(1 - bend, bend, 0, 0)));
            }
        }
        for (uint ring = 0; ring < rings; ring++)
            for (uint side = 0; side < sides; side++)
            {
                var a = ring * (sides + 1) + side;
                var (b, c, d) = (a + 1, a + sides + 1, a + sides + 2);
                mesh.Indices.AddRange([a, c, b, b, c, d]);
            }
        return mesh;
    }

    private static (int Index, float Blend) Split(float at, int count)
    {
        var index = Math.Clamp((int)at, 0, count - 1);
        return (index, at - index);
    }

    /// <summary>The bone above a place along a chain and how much of the next one it takes, so that the skin bends smoothly at the joints.</summary>
    private static (int Above, float Next) Joint(float along)
    {
        var at = along * Bones - 0.5f;
        return at <= 0 ? (0, 0) : at >= Bones - 1 ? (Bones - 1, 0) : ((int)at, at - (int)at);
    }
}
