using System.Numerics;
using Vultured;
using Vultured.Animation;
using Silk.NET.Input;

internal sealed partial class AnimationScene
{
    // Off to the side of the parade ground, where no other view looks.
    private static readonly Vector3 Faces = new(70, 0, 80);
    private Node _face = null!;
    private Node _chatter = null!;
    private FaceScript _faceScript = null!;

    /// <summary>
    /// Two heads made in code with the same morph targets. A script plays expressions, blinks and mouth shapes on the left one.
    /// The right one is skinned: a clip turns its neck while a layer above plays the weights of another clip.
    /// </summary>
    private ImportedModel AddFaceStation()
    {
        var skinned = FaceModel.Create();
        var plain = skinned with { Skins = [], Animations = [], Nodes = [.. skinned.Nodes.Select(node => node with { Skin = -1 })] };
        var floor = Add("Face stage", Shared.Cube, NoInk(Paint(new(0.2f, 0.24f, 0.3f, 1))), Faces + new Vector3(0, -0.1f, -4), new(24, 0.2f, 14));
        floor.MeshRenderer!.Material!.Roughness = 0.9f;

        _face = Head("Actor", plain, new(-1.35f, 1.6f, 0));
        _face.Components = new()
        {
            MorphTargets = new MorphTargetsSettings
            {
                Expressions =
                [
                    new() { Name = "Happy", Blend = 0.35f, Weights = [new("smile", 1), new("browUp", 0.35f)] },
                    new() { Name = "Surprised", Blend = 0.15f, Weights = [new("browUp", 1), new("oh", 0.9f)] },
                    new() { Name = "Angry", Blend = 0.3f, Weights = [new("browDown", 1), new("frown", 0.8f), new("eyeBlinkLeft", 0.3f), new("eyeBlinkRight", 0.3f)] },
                    new() { Name = "Sad", Blend = 0.6f, Weights = [new("browInnerUp", 1), new("frown", 0.7f)] },
                ],
            },
        };
        _chatter = Head("Chatter", skinned, new(1.35f, 1.6f, 0));
        _chatter.Components = new()
        {
            Animator = new AnimatorSettings { Asset = "face", ClipIndex = 0, Layers = [new() { Name = "Face", Motion = "Chat" }] },
        };
        return skinned;

        Node Head(string name, ImportedModel data, Vector3 offset)
        {
            var node = Scene.Root.Add(ModelHierarchy.CreateHierarchy(data, "face"));
            node.Name = name;
            node.Transform.Position = Faces + offset;
            DressMannequin(node, Own(Model.Create(Device, Renderer, data)));
            return node;
        }
    }

    private void AddFaceScript() => _faceScript = _runtime!.App.AddBehaviour<FaceScript>(_face);

    private void DrawFaceLabels()
    {
        DrawWorldLabel($"Script: {_faceScript.Shown}", Faces + new Vector3(-1.35f, 3.05f, 0));
        DrawWorldLabel("Clips: skin and weights", Faces + new Vector3(1.35f, 3.05f, 0));
        DrawHint($"P  {(_paused ? "Resume" : "Pause")}    X  Next expression    C  Closer");
    }
}

/// <summary>
/// Example of morph targets from a script. It plays the expressions of the node's Morph targets component in turn, and X skips
/// to the next. <see cref="EyeBlink"/> closes the eyes over whatever shows, and <see cref="Visemes"/> turns two values into
/// mouth shapes while the face talks, which it does in the second half of each expression.
/// </summary>
internal sealed class FaceScript : KeyScript
{
    /// <summary>Seconds that an expression stays.</summary>
    [Range(0.5f, 10)] public float Hold = 2.6f;

    private MorphTargets _face = null!;
    private EyeBlink _eyes = null!;
    private Visemes _mouth = null!;
    private float _age;
    private int _next;
    private bool _paused, _report;

    public string Shown => _face.Expression ?? "neutral";

    public override void Start()
    {
        _face = App.GetMorphTargets(Node)!;
        _eyes = new(_face, seed: 4) { MinPause = 0.8f, MaxPause = 2.4f };
        _mouth = new(_face);
        PlayNext();
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.P)) _paused = !_paused;
        if (Pressed(Key.X))
        {
            PlayNext();
            _report = true;
        }
        if (_paused) return;
        _age += time.Delta;
        if (_age > Hold) PlayNext();
        _eyes.Update(time.Delta);

        // A stand-in for the loudness of a voice and for the sound it makes.
        var talking = _age > Hold / 2;
        _mouth.Shape = (MathF.Sin(_age * 7) + 1) / 2 * (_mouth.Shapes.Count - 1);
        _mouth.Open = talking ? 0.8f * MathF.Abs(MathF.Sin(_age * 11)) : 0;
        if (talking) _mouth.Update(time.Delta);
        else _mouth.Stop();

        if (!_report || _face.Blending) return;
        _report = false;
        Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"Animation demo: the face looks {Shown}, browUp {_face["browUp"]:0.00}, oh {_face["oh"]:0.00}, smile {_face["smile"]:0.00} of {_face.Count} targets"));
    }

    private void PlayNext()
    {
        _face.Play(_face.Expressions[_next].Name);
        _next = (_next + 1) % _face.Expressions.Count;
        _age = 0;
    }
}

/// <summary>
/// A cartoon head as an importer would return it, generated here: skin with lids, eyes, and dark brows and pupils, and a mouth.
/// Every part has the same targets, as glTF asks, and a target that leaves a part alone costs nothing there.
/// </summary>
internal static class FaceModel
{
    private static readonly Vector3 Size = new(0.9f, 1.05f, 0.9f);
    private static readonly Vector3 Eye = new(0.33f, 0.2f, 0.72f);
    private const float EyeRadius = 0.2f;
    private static readonly string[] Targets =
        ["smile", "frown", "browUp", "browDown", "browInnerUp", "eyeBlinkLeft", "eyeBlinkRight", "aa", "ih", "ou", "ee", "oh"];

    public static ImportedModel Create()
    {
        var parts = new[] { Skin(), Eyes(), Dark(), Mouth() };
        foreach (var part in parts)
            part.SkinWeights.AddRange(part.Vertices.Select(vertex =>
            {
                var head = Smooth((vertex.Position.Y + 1.5f) / 0.7f);
                return new SkinWeights(0, 1, 0, 0, new(1 - head, head, 0, 0));
            }));
        ImportedMaterial Paint(string name, Vector4 color, float roughness) =>
            new(name, color, -1, -1, -1, -1, -1, 0, roughness, null, null, AlphaMode.Opaque, 0.5f);

        const float neck = -1.1f;
        Quaternion Turn(float yaw, float pitch) => Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0);
        // Which targets the chatting clip shows, a fifth of a second each.
        (string Name, float Weight)[][] chat =
        [
            [], [("aa", 0.9f)], [("ee", 0.7f), ("smile", 0.3f)], [("ou", 1), ("browUp", 0.5f)], [("aa", 0.6f), ("browUp", 0.8f)], [("oh", 0.8f)],
            [("smile", 0.8f)], [("smile", 1), ("eyeBlinkLeft", 1), ("eyeBlinkRight", 1)], [("smile", 1)], [("ih", 0.9f), ("smile", 0.4f)], [],
        ];
        return new("Face",
            [
                new("Shoulders", default, Quaternion.Identity, Vector3.One, -1, [1], -1, -1),
                new("Head bone", new(0, neck, 0), Quaternion.Identity, Vector3.One, 0, [], -1, -1),
                new("Face", default, Quaternion.Identity, Vector3.One, -1, [], 0, 0),
            ], [0, 2],
            [new("Face", [.. parts.Select((part, index) => new ImportedPrimitive(part, index))])],
            [
                Paint("Skin", new(0.93f, 0.62f, 0.42f, 1), 0.55f), Paint("Eyes", new(0.95f, 0.95f, 0.93f, 1), 0.2f),
                Paint("Brows", new(0.05f, 0.035f, 0.03f, 1), 0.4f), Paint("Mouth", new(0.35f, 0.03f, 0.05f, 1), 0.45f),
            ], [],
            [new("Head", [0, 1], [Matrix4x4.Identity, Matrix4x4.CreateTranslation(0, -neck, 0)])],
            [
                new("Look about", [new RotationChannel(1, AnimationInterpolation.Linear, [0, 0.8f, 2, 3, 4],
                    [Quaternion.Identity, Turn(0.45f, 0.08f), Turn(-0.4f, -0.12f), Turn(-0.1f, 0.2f), Quaternion.Identity])]),
                new("Chat", [new MorphWeightChannel(2, AnimationInterpolation.Linear, [.. chat.Select((_, index) => index * 0.2f)],
                    [.. chat.Select(key => Targets.Select(target => key.FirstOrDefault(item => item.Name == target).Weight).ToArray())])]),
            ]);
    }

    private static MeshData Skin()
    {
        var mesh = new MeshData();
        // The head, with a nose.
        Grid(mesh, 72, 48, (u, v) =>
        {
            var (sinU, cosU) = MathF.SinCos(u * MathF.Tau);
            var (sinV, cosV) = MathF.SinCos((v - 0.5f) * MathF.PI);
            var at = new Vector3(-sinU * cosV, sinV, -cosU * cosV) * Size;
            return at.Z > 0 ? at + new Vector3(0, 0, 0.17f * Bump(at, new(0, -0.06f), 0.11f)) : at;
        });
        Grid(mesh, 32, 10, (u, v) =>
        {
            var (sin, cos) = MathF.SinCos(u * MathF.Tau);
            return new(-sin * 0.36f, -1.6f + v * 0.85f, -cos * 0.36f);
        });
        var body = mesh.Vertices.Count;
        foreach (var side in new[] { -1, 1 }) Grid(mesh, 24, 16, (u, v) => Lid(side, u, v, 0));
        var lids = (mesh.Vertices.Count - body) / 2;
        Morph(mesh, (target, vertex, index) =>
        {
            var at = vertex.Position;
            if (index >= body)
            {
                var side = index - body < lids ? -1 : 1;
                // The left eye of the head, which looks along +Z, is at +X.
                return target == (side > 0 ? "eyeBlinkLeft" : "eyeBlinkRight") ? Lid(side, vertex.TexCoord.X, vertex.TexCoord.Y, 1) : at;
            }
            if (at.Z <= 0 || at.Y < -1.1f) return at;
            var cheek = Bump(at, new(0.45f, -0.25f), 0.2f) + Bump(at, new(-0.45f, -0.25f), 0.2f);
            var chin = Smooth((-0.45f - at.Y) / 0.4f) * Smooth(at.Z / 0.3f);
            return target switch
            {
                "smile" => at + new Vector3(0, 0.05f, 0.09f) * cheek,
                "aa" => at - new Vector3(0, 0.14f, 0) * chin,
                "oh" => at - new Vector3(0, 0.1f, 0) * chin,
                "ou" => at + new Vector3(0, 0, -0.05f) * cheek,
                _ => at,
            };
        });
        return mesh;
    }

    /// <summary>A lid over an eye, folded above it and drawn down over it as it closes.</summary>
    private static Vector3 Lid(int side, float u, float v, float closed)
    {
        var bottom = float.Lerp(0.75f, -0.9f, closed);
        var (sinA, cosA) = MathF.SinCos(float.Lerp(bottom, 1.45f, v));
        var (sinB, cosB) = MathF.SinCos((u - 0.5f) * 2.9f);
        return Eye * new Vector3(side, 1, 1) + new Vector3(sinB * cosA, sinA, cosB * cosA) * (EyeRadius + 0.018f);
    }

    private static MeshData Eyes()
    {
        var mesh = new MeshData();
        foreach (var side in new[] { -1, 1 }) Ball(mesh, Eye * new Vector3(side, 1, 1), new(EyeRadius));
        Morph(mesh, static (_, vertex, _) => vertex.Position);
        return mesh;
    }

    private static MeshData Dark()
    {
        var mesh = new MeshData();
        foreach (var side in new[] { -1, 1 }) Ball(mesh, Eye * new Vector3(side, 1, 1) + new Vector3(0, 0, EyeRadius * 0.6f), new(0.09f, 0.09f, 0.086f));
        var brows = mesh.Vertices.Count;
        foreach (var side in new[] { -1, 1 }) Grid(mesh, 16, 4, (u, v) => Brow(side, u, v, ""));
        var one = (mesh.Vertices.Count - brows) / 2;
        Morph(mesh, (target, vertex, index) => index < brows ? vertex.Position : Brow(index - brows < one ? -1 : 1, vertex.TexCoord.X, vertex.TexCoord.Y, target));
        return mesh;
    }

    private static Vector3 Brow(int side, float u, float v, string target)
    {
        // From 0 at the nose to 1 at the temple.
        var outward = side > 0 ? u : 1 - u;
        var lift = target switch { "browUp" => 0.14f, "browDown" => -0.13f * (1 - outward), "browInnerUp" => 0.15f * (1 - outward) - 0.05f * outward, _ => 0 };
        var x = 0.14f + 0.4f * outward;
        return OnFace(side * x, 0.47f + 0.07f * MathF.Sin(outward * MathF.PI) + lift + 0.075f * (v - 0.5f) * (1.2f - 0.6f * outward), 0.05f);
    }

    private static MeshData Mouth()
    {
        var mesh = new MeshData();
        Grid(mesh, 32, 10, (u, v) => Lips(u, v, ""));
        Morph(mesh, static (target, vertex, _) => Lips(vertex.TexCoord.X, vertex.TexCoord.Y, target));
        return mesh;
    }

    private static Vector3 Lips(float u, float v, string target)
    {
        var (wide, open, corners, drop) = target switch
        {
            "smile" => (0.42f, 0.05f, 0.15f, -0.04f), "frown" => (0.3f, 0.03f, -0.13f, 0.03f),
            "aa" => (0.27f, 0.17f, 0, -0.08f), "ih" => (0.33f, 0.07f, 0.02f, -0.01f), "ou" => (0.1f, 0.08f, 0, -0.01f),
            "ee" => (0.4f, 0.06f, 0.04f, 0), "oh" => (0.17f, 0.17f, 0, -0.06f), _ => (0.29f, 0.022f, 0.02f, 0f),
        };
        var side = 2 * u - 1;
        return OnFace(side * wide, -0.45f + drop + corners * side * side + open * (2 * v - 1) * MathF.Sqrt(MathF.Max(0, 1 - side * side)), 0.035f);
    }

    /// <summary>A point of the face seen from the front, <paramref name="lift"/> off the skin.</summary>
    private static Vector3 OnFace(float x, float y, float lift) =>
        new(x, y, Size.Z * MathF.Sqrt(MathF.Max(0, 1 - x * x / (Size.X * Size.X) - y * y / (Size.Y * Size.Y))) + lift);

    private static void Morph(MeshData mesh, Func<string, Vertex, int, Vector3> move)
    {
        foreach (var target in Targets)
        {
            var index = 0;
            mesh.AddMorphTarget(target, vertex => move(target, vertex, index++));
        }
    }

    private static void Ball(MeshData mesh, Vector3 center, Vector3 radius) => Grid(mesh, 32, 20, (u, v) =>
    {
        var (sinU, cosU) = MathF.SinCos(u * MathF.Tau);
        var (sinV, cosV) = MathF.SinCos((v - 0.5f) * MathF.PI);
        return center + new Vector3(-sinU * cosV, sinV, -cosU * cosV) * radius;
    });

    /// <summary>Adds a surface over u to the right and v upwards, as seen from outside, with normals from its slopes.</summary>
    private static void Grid(MeshData mesh, int across, int up, Func<float, float, Vector3> at)
    {
        const float step = 1e-3f;
        var first = (uint)mesh.Vertices.Count;
        for (var row = 0; row <= up; row++)
            for (var column = 0; column <= across; column++)
            {
                var (u, v) = (column / (float)across, row / (float)up);
                // The poles and edges take the slopes a little inside.
                var (inU, inV) = (Math.Clamp(u, 2 * step, 1 - 2 * step), Math.Clamp(v, 2 * step, 1 - 2 * step));
                var right = at(inU + step, inV) - at(inU - step, inV);
                var normal = Vector3.Normalize(Vector3.Cross(right, at(inU, inV + step) - at(inU, inV - step)));
                mesh.Vertices.Add(new(at(u, v), normal, new(u, v), new(Vector3.Normalize(right), 1)));
            }
        for (uint row = 0; row < up; row++)
            for (uint column = 0; column < across; column++)
            {
                var a = first + row * ((uint)across + 1) + column;
                var c = a + (uint)across + 1;
                mesh.Indices.AddRange([a, a + 1, c, a + 1, c + 1, c]);
            }
    }

    private static float Bump(Vector3 at, Vector2 center, float width) =>
        MathF.Exp(-Vector2.DistanceSquared(new(at.X, at.Y), center) / (2 * width * width));

    private static float Smooth(float value)
    {
        value = Math.Clamp(value, 0, 1);
        return value * value * (3 - 2 * value);
    }
}
