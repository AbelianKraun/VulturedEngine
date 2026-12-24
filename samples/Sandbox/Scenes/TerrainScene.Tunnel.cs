using System.Numerics;
using Vultured;
using Vultured.Physics;
using Silk.NET.Input;

/// <summary>
/// The tunnel station of the terrain scene: a hillside in nine materials with a tunnel mouth in it. The mouth is a hole in
/// the terrain; the tunnel behind it is ordinary meshes and colliders, and a ball rolls in. <see cref="TunnelMouth"/> cuts
/// the hole and paints the hillside while the scene runs.
/// </summary>
internal partial class TerrainScene
{
    /// <summary>The middle of the mouth. The tunnel runs from it towards -X, its walls on whole cells of the terrain.</summary>
    private static readonly Vector2 Mouth = new(119, 148);
    private const float TunnelSlope = 0.07f;
    private PhysicsBody? _ball;
    private bool _ballInside;

    /// <summary>The built-in four, five materials with their own maps and seven tints of those.</summary>
    private static TerrainLayer[] HillsideLayers()
    {
        TerrainLayer[] made =
        [
            StationMaterials.Cobble(), StationMaterials.Gravel(), StationMaterials.CrackedClay(), StationMaterials.Moss(), StationMaterials.RippledSand(),
        ];
        var tints = new[]
        {
            ("Red cobble", 0, new Vector3(1.3f, 0.6f, 0.5f)), ("Dark gravel", 1, new Vector3(0.4f)), ("Ochre clay", 2, new Vector3(1.4f, 1.1f, 0.4f)),
            ("Dry moss", 3, new Vector3(1.8f, 1.2f, 0.7f)), ("Black sand", 4, new Vector3(0.25f, 0.25f, 0.3f)), ("Blue cobble", 0, new Vector3(0.55f, 0.75f, 1.2f)),
            ("White gravel", 1, new Vector3(1.8f)),
        };
        return [.. TerrainLayer.Defaults(), .. made, .. tints.Select(tint => made[tint.Item2] with { Name = tint.Item1, Tint = tint.Item3 })];
    }

    private float MouthFloor => _field.GetHeight(Mouth.X + 2, Mouth.Y) + 0.15f;

    /// <summary>A pose in the tunnel: metres in from the mouth, up from its floor and across.</summary>
    private Matrix4x4 InTunnel(float depth, float up, float across) => Matrix4x4.CreateTranslation(-depth, up, across)
        * Matrix4x4.CreateRotationZ(TunnelSlope) * Matrix4x4.CreateTranslation(Mouth.X + 2, MouthFloor, Mouth.Y);

    private void LoadTunnel()
    {
        var concrete = Paint(new Vector4(0.42f, 0.40f, 0.37f, 1), roughness: 0.85f);
        var timber = Paint(new Vector4(0.30f, 0.19f, 0.10f, 1), roughness: 0.8f);
        // The floor reaches 9 m out of the hill as a timber deck.
        Slab(new(11, 0.3f, 4), depth: -4, up: -0.15f, across: 0, timber);
        Slab(new(26, 0.3f, 4), depth: 14.5f, up: -0.15f, across: 0, concrete);
        Slab(new(27.5f, 4.6f, 0.8f), depth: 13.75f, up: 2f, across: -2.4f, concrete);
        Slab(new(27.5f, 4.6f, 0.8f), depth: 13.75f, up: 2f, across: 2.4f, concrete);
        Slab(new(27.5f, 0.6f, 5.6f), depth: 13.75f, up: 4.3f, across: 0, concrete);
        Slab(new(0.6f, 5, 5.6f), depth: 27.5f, up: 2, across: 0, concrete);
        for (var depth = 3f; depth < 27; depth += 8)
            AddPointLight(InTunnel(depth, 3.4f, 0).Translation, new Vector3(1, 0.62f, 0.28f) * 14, range: 11);

        var mouth = Scene.Root.Add(new Node("Tunnel mouth"));
        mouth.Transform.Position = new(Mouth.X, MouthFloor, Mouth.Y);
        _runtime.App.AddBehaviour<TunnelMouth>(mouth);
        if (_physics is null) return;
        _ball = _physics.AddBody(new ColliderShape.Sphere(0.7f), Shared.Sphere, Paint(new Vector4(0.85f, 0.16f, 0.08f, 1), roughness: 0.3f),
            new Vector3(1.4f), InTunnel(-8.5f, 0.75f, 0).Translation);
        ReleaseBall();

        void Slab(Vector3 size, float depth, float up, float across, Material material)
        {
            var pose = InTunnel(depth, up, across);
            var rotation = Quaternion.CreateFromRotationMatrix(pose);
            var node = Scene.Root.Add(new Node("Tunnel", Shared.Cube, material));
            node.Transform.Scale = size;
            node.Transform.Rotation = rotation;
            node.Transform.Position = pose.Translation;
            _physics?.World.CreateStatic(new ColliderShape.Box(size / 2), pose.Translation, rotation);
        }
    }

    private void ReleaseBall()
    {
        if (_ball is null) return;
        _ball.SetPose(InTunnel(-8.5f, 0.75f, 0).Translation, Quaternion.Identity);
        _ball.LinearVelocity = new(-6.5f, 0, 0);
        _ball.AngularVelocity = new(0, 0, 6.5f / 0.7f);
        _ballInside = false;
    }

    private void UpdateTunnel()
    {
        if (_ball is null || _ballInside) return;
        var position = _ball.Position;
        var cover = _field.GetHeight(position.X, position.Z) - position.Y;
        if (cover < 1.5f || !_field.HasGround(position.X, position.Z)) return;
        _ballInside = true;
        Log.Info(FormattableString.Invariant($"Tunnel: the ball rolled through the hole and is {cover:F1} m under the hill at x {position.X:F1}."));
    }

    private bool AtTunnel => Vector2.Distance(new(Scene.MainCamera.Position.X, Scene.MainCamera.Position.Z), Mouth) < 60;

    private void ViewTunnel() => PlaceCamera(new(Mouth.X + 18, MouthFloor + 4.2f, Mouth.Y + 5.5f), new(Mouth.X - 3, MouthFloor + 2.2f, Mouth.Y));
}

/// <summary>
/// Paints the hillside around its node's tunnel and cuts the mouth, all through <c>App.Terrain</c>. H closes the hole and
/// opens it again, M repaints the hillside with another material and N covers the terrain with every layer it has.
/// </summary>
internal sealed class TunnelMouth : KeyScript
{
    /// <summary>Metres in from the node of the squares that make up the hole. Past them the hill covers the tunnel's roof.</summary>
    private static readonly float[] Cuts = [0, 2, 3];
    private static readonly string[] Materials = ["Moss", "Ochre clay", "Blue cobble", "Black sand"];
    private int _material;

    private Vector2 Center => new(Node.Transform.Position.X, Node.Transform.Position.Z);

    public override void Start()
    {
        Stroke("Moss", new(-14, -9), 13);
        Stroke("Rippled sand", new(12, 3), 13);
        Stroke("Cracked clay", new(-8, 13), 10);
        Stroke("Rock", new(-7, -1), 5);
        Stroke("Gravel", new(3, 0), 7);
        for (var x = 1f; x < 24; x += 1.5f) Stroke("Cobble", new(x, 6 + 3 * MathF.Sin(x * 0.2f)), 2.2f);
        Open();
        var terrain = App.Terrain;
        Log.Info(FormattableString.Invariant(
            $"Tunnel: {terrain.Layers.Count} layers, {terrain.Heightfield!.Holes.Count} cells cut, moss covers {terrain.GetCoverage(terrain.FindLayer("Moss")):P2} of the terrain."));
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.H))
        {
            if (App.Terrain.HasGround(Center.X, Center.Y)) Open();
            else foreach (var x in Cuts) App.Terrain.FillHole(Center - new Vector2(x, 0), 2, square: true);
            Log.Info($"Tunnel: the hole is {(App.Terrain.HasGround(Center.X, Center.Y) ? "filled" : "open")}.");
        }
        if (Pressed(Key.M))
        {
            var name = Materials[++_material % Materials.Length];
            Stroke(name, new(-14, -9), 13);
            var at = Center + new Vector2(-14, -9);
            Log.Info($"Tunnel: painted {App.Terrain.Layers[App.Terrain.GetWeights(at.X, at.Y).Dominant]} above the mouth.");
        }
        if (Pressed(Key.N)) PaintEverything();
    }

    /// <summary>Takes away the ground between the tunnel's walls, from the mouth to where the roof is under the hill.</summary>
    private void Open()
    {
        foreach (var x in Cuts) App.Terrain.CutHole(Center - new Vector2(x, 0), 2, square: true);
    }

    private void PaintEverything()
    {
        var terrain = App.Terrain;
        var side = terrain.Heightfield!.WorldSize;
        const int patches = 24;
        for (var z = 0; z < patches; z++)
        for (var x = 0; x < patches; x++)
            terrain.Paint((x * 5 + z * 7) % terrain.Layers.Count, terrain.Heightfield.Origin + new Vector2(x + 0.5f, z + 0.5f) * (side / patches),
                side / patches, 0.8f, 0.8f);
        Log.Info($"Tunnel: painted all {terrain.Layers.Count} layers.");
    }

    private void Stroke(string layer, Vector2 offset, float radius) =>
        App.Terrain.Paint(App.Terrain.FindLayer(layer), Center + offset, radius, strength: 1, falloff: 0.35f);
}

/// <summary>Seamless materials made in code: a height image, and the colour, normals, roughness and occlusion that follow from it.</summary>
internal static class StationMaterials
{
    private const int Size = 256;

    public static TerrainLayer Cobble() => Make("Cobble", 0.4f, 0.85f, 5, new(0.20f, 0.17f, 0.15f), new(0.55f, 0.52f, 0.50f),
        (u, v) => { var (near, next) = Cells(u, v, 7, 3); return MathF.Min(1, (next - near) * 1.6f); });

    public static TerrainLayer Gravel() => Make("Gravel", 0.5f, 0.95f, 3, new(0.24f, 0.21f, 0.18f), new(0.62f, 0.58f, 0.52f),
        (u, v) => { var (near, next) = Cells(u, v, 22, 9); return MathF.Min(1, (next - near) * 1.3f); });

    public static TerrainLayer CrackedClay() => Make("Cracked clay", 0.3f, 0.8f, 6, new(0.22f, 0.09f, 0.05f), new(0.58f, 0.28f, 0.16f),
        (u, v) => { var (near, next) = Cells(u, v, 5, 21); return MathF.Min(1, (next - near) * 9); });

    public static TerrainLayer Moss() => Make("Moss", 0.35f, 1, 3, new(0.05f, 0.10f, 0.02f), new(0.26f, 0.38f, 0.08f),
        (u, v) => { var (near, _) = Cells(u, v, 14, 33); return MathF.Max(0, 1 - near * 1.2f); });

    public static TerrainLayer RippledSand() => Make("Rippled sand", 0.25f, 0.9f, 4, new(0.52f, 0.40f, 0.24f), new(0.78f, 0.64f, 0.42f),
        (u, v) => 0.5f + 0.5f * MathF.Sin(MathF.Tau * (9 * v + 0.25f * MathF.Sin(MathF.Tau * 2 * u) + 0.12f * MathF.Sin(MathF.Tau * (3 * u + 2 * v)))));

    private static TerrainLayer Make(string name, float tiling, float roughness, float bumps, Vector3 low, Vector3 high, Func<float, float, float> height)
    {
        var heights = new float[Size * Size];
        Parallel.For(0, Size, y =>
        {
            for (var x = 0; x < Size; x++) heights[y * Size + x] = height((x + 0.5f) / Size, (y + 0.5f) / Size);
        });
        var (color, normal, rough, occlusion) = (new byte[Size * Size * 4], new byte[Size * Size * 4], new byte[Size * Size * 4], new byte[Size * Size * 4]);
        for (var y = 0; y < Size; y++)
        for (var x = 0; x < Size; x++)
        {
            var h = At(x, y);
            var slope = new Vector2(At(x - 1, y) - At(x + 1, y), At(x, y + 1) - At(x, y - 1)) * bumps;
            var n = Vector3.Normalize(new(slope, 1)) * 0.5f + new Vector3(0.5f);
            var i = (y * Size + x) * 4;
            Write(color, i, Vector3.Lerp(low, high, h), h);
            Write(normal, i, n, 1);
            Write(rough, i, new(1 - 0.35f * h), 1);
            Write(occlusion, i, new(0.45f + 0.55f * MathF.Sqrt(h)), 1);
        }
        return new TerrainLayer(name, color, Size, tiling, roughness) { NormalMap = normal, RoughnessMap = rough, OcclusionMap = occlusion };

        float At(int x, int y) => heights[(y + Size) % Size * Size + (x + Size) % Size];
    }

    private static void Write(byte[] pixels, int i, Vector3 rgb, float alpha)
    {
        (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (Byte(rgb.X), Byte(rgb.Y), Byte(rgb.Z), Byte(alpha));
        static byte Byte(float value) => (byte)(Math.Clamp(value, 0, 1) * 255 + 0.5f);
    }

    /// <summary>Distances to the nearest and second nearest of <paramref name="count"/> by <paramref name="count"/> scattered points, in cells, wrapping.</summary>
    private static (float Near, float Next) Cells(float u, float v, int count, int seed)
    {
        var p = new Vector2(u, v) * count;
        var (cx, cy) = ((int)p.X, (int)p.Y);
        var (near, next) = (9f, 9f);
        for (var y = cy - 1; y <= cy + 1; y++)
        for (var x = cx - 1; x <= cx + 1; x++)
        {
            var random = new Random(seed * 7919 + (y + count) % count * 1009 + (x + count) % count);
            var distance = Vector2.Distance(p, new Vector2(x + 0.15f + 0.7f * random.NextSingle(), y + 0.15f + 0.7f * random.NextSingle()));
            if (distance < near) (near, next) = (distance, near);
            else if (distance < next) next = distance;
        }
        return (near, next);
    }
}
