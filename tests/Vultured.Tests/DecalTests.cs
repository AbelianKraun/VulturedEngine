using System.Numerics;

namespace Vultured.Tests;

public sealed class DecalTests
{
    [Fact]
    public void RotatedAndScaledBoxMapsToUvAndRejectsPointsOutsideItsDepth()
    {
        var pose = DecalProjection.AtSurface(new(3, -1, 2), new(1, 0, 1));
        var decal = new DecalInstance(pose, default, new() { Size = new(2, 4, .25f) });
        var box = DecalProjection.Box(in decal);
        Assert.True(Matrix4x4.Invert(box, out var inverse));

        Assert.True(DecalProjection.TryUv(pose.Translation, inverse, out var center));
        Assert.Equal(new Vector2(.5f), center);
        var nearTopLeft = Vector3.Transform(new Vector3(-.25f, .375f, .2f), box);
        Assert.True(DecalProjection.TryUv(nearTopLeft, inverse, out var uv));
        Assert.InRange(uv.X, .24999f, .25001f);
        Assert.InRange(uv.Y, .12499f, .12501f);
        Assert.False(DecalProjection.TryUv(Vector3.Transform(new Vector3(0, 0, .51f), box), inverse, out _));
        Assert.False(DecalProjection.TryUv(Vector3.Transform(new Vector3(.51f, 0, 0), box), inverse, out _));
    }

    [Fact]
    public void GrazingFadeIsSmoothAndRejectsBackFaces()
    {
        var angles = DecalProjection.AngleCosines(40, 70);
        Assert.Equal(0, DecalProjection.AngleFade(-1, angles));
        Assert.Equal(0, DecalProjection.AngleFade(angles.X, angles));
        Assert.Equal(.5f, DecalProjection.AngleFade((angles.X + angles.Y) / 2, angles), 5);
        Assert.Equal(1, DecalProjection.AngleFade(angles.Y, angles));
        Assert.Equal(1, DecalProjection.AngleFade(1, angles));
    }

    [Fact]
    public void PoolEvictsOldestAndExpiresEntriesWithoutReusingHandles()
    {
        var pool = new DecalPool { Budget = 2 };
        DecalHandle Spawn(float lifetime) => pool.Spawn(default, Vector3.Zero, Vector3.UnitY, Vector3.One, lifetime);
        var oldest = Spawn(10);
        var expiring = Spawn(.5f);
        var current = Spawn(float.PositiveInfinity);
        Assert.False(pool.TryGet(oldest, out _));
        Assert.True(pool.TryGet(expiring, out _));
        pool.Update(.5f);
        Assert.False(pool.Remove(expiring));
        Assert.True(pool.TryGet(current, out var instance));
        Assert.True(pool.Set(current, instance with { Settings = instance.Settings with { Blend = .2f } }));
        Assert.True(pool.TryGet(current, out instance));
        Assert.Equal(.2f, instance.Settings.Blend);
        pool.Clear();
        Assert.False(pool.TryGet(current, out _));
        Assert.NotEqual(current, Spawn(1));
        pool.Budget = 0;
        Assert.Equal(default, Spawn(1));
        Assert.Equal(0, pool.Count);
    }

    [Fact]
    public void AuthoredDecalAndSceneSettingsRoundTripWithoutTemporaryDecals()
    {
        var scene = new Scene { DecalsEnabled = false };
        scene.Decals.Budget = 8;
        var settings = new DecalSettings
        {
            AlbedoTexture = "Marks/paint.png", NormalTexture = "Marks/paint-n.png",
            Size = new(4, 3, .15f), Tint = new(.8f, .2f, .1f, .9f), ReceiveMask = 0x80000002,
            Roughness = .36f, Metallic = .17f, SortOrder = -3, AngleStart = 25, FadeEnd = 55,
        };
        var node = scene.Root.Add(new Node("Paint") { Components = new NodeComponents { Decal = settings } });
        node.Transform.Position = new(5, 1, 2);
        scene.Decals.Spawn(default, Vector3.Zero, Vector3.UnitZ, Vector3.One, 2);

        var copy = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(settings, copy.Root.Find("Paint")!.Components!.Decal);
        Assert.Equal(node.Transform.Position, copy.Root.Find("Paint")!.Transform.Position);
        Assert.Equal(8, copy.Decals.Budget);
        Assert.False(copy.DecalsEnabled);
        Assert.Equal(0, copy.Decals.Count);
    }

    private static readonly Vector3 Eye = new(0, 4, 6);
    private static readonly Matrix4x4 View = Matrix4x4.CreateLookAt(Eye, Vector3.Zero, Vector3.UnitY)
        * Matrix4x4.CreatePerspectiveFieldOfView(1, 16f / 9, 0.1f, 200);

    private static DecalInstance Ground(Vector3 position, DecalSettings? settings = null, DecalMaterial material = default) =>
        new(DecalProjection.AtSurface(position, Vector3.UnitY), material, settings ?? new() { Size = new(1, 1, 0.5f) });

    private static DecalBatcher Batch(out int count, bool yUp, Func<Texture?, bool, int>? layer, params DecalInstance[] decals)
    {
        var batcher = new DecalBatcher();
        batcher.Begin(decals);
        count = batcher.Prepare(View, Eye, uint.MaxValue, yUp, layer ?? ((_, _) => -1));
        return batcher;
    }

    // The tiles, counted from the top-left, whose list holds the decal at index 0.
    private static List<(int X, int Y)> TilesOfFirst(DecalBatcher batcher)
    {
        var words = batcher.TileWords;
        var tiles = new List<(int, int)>();
        for (var y = 0; y < DecalBatcher.TilesY; y++)
        for (var x = 0; x < DecalBatcher.TilesX; x++)
        {
            var header = 2 * (y * DecalBatcher.TilesX + x);
            for (var i = words[header]; i < words[header + 1]; i++)
                if (words[(int)i] == 0) tiles.Add((x, y));
        }
        return tiles;
    }

    [Fact]
    public void BatcherPacksDecalsInSortOrderAndListsThemPerScreenTile()
    {
        var settings = new DecalSettings
        {
            Size = new(2, 2, 0.5f), Tint = new(1, 0.5f, 0.25f, 0.8f), Blend = 0.7f, AlbedoWeight = 0.6f, Roughness = 0.3f,
            Metallic = 0.2f, NormalStrength = 1.5f, ReceiveMask = 6, AngleStart = 30, AngleEnd = 60, FadeStart = 10, FadeEnd = 50,
        };
        using var albedo = new DynamicTexture(4, 4);
        using var normal = new DynamicTexture(4, 4, srgb: false);
        var late = Ground(new(1, 0, 0), settings with { SortOrder = 1 });
        var first = Ground(Vector3.Zero, settings, new DecalMaterial(albedo, normal));
        var second = Ground(new(-1, 0, 0), settings);
        var batcher = Batch(out var count, true, (texture, isNormal) => texture is null ? -1 : isNormal ? 37 : 5, late, first, second);

        Assert.Equal(3, count);
        var packed = batcher.Visible[0];
        Assert.Equal(new Vector4(5, 37, 1.5f, (float)DecalMask.Paint), packed.Maps);
        Assert.Equal(settings.Tint, packed.Tint);
        Assert.Equal(new Vector4(0.7f, 0.6f, 0.3f, 0.2f), packed.Surface);
        Assert.Equal(6u, packed.ReceiveMask);
        Assert.Equal(DecalProjection.AngleCosines(30, 60), new Vector2(packed.Fade.X, packed.Fade.Y));
        Assert.Equal(new Vector2(10, 50), new Vector2(packed.Fade.Z, packed.Fade.W));
        // On the ground the box's U runs along -X (DecalProjection.AtSurface).
        Assert.Equal(new Vector3(-0.5f, 0, 0), Vector3.Transform(new Vector3(1, 0, 0), packed.WorldToBox));
        Assert.Equal(-1, batcher.Visible[1].Maps.X);
        Assert.Equal(new Vector3(0.5f, 0, 0), Vector3.Transform(Vector3.Zero, batcher.Visible[2].WorldToBox));
        // The screen centre sees all three, in draw order.
        var words = batcher.TileWords;
        var centre = 2 * (9 * DecalBatcher.TilesX + 16);
        Assert.Equal([0u, 1u, 2u], words[(int)words[centre]..(int)words[centre + 1]].ToArray());
    }

    [Fact]
    public void TilesCountRowsFromTheTopInEitherClipConvention()
    {
        // Far along the ground, the decal lies above the screen centre.
        var far = Ground(new(0, 0, -8));
        var up = TilesOfFirst(Batch(out _, yUp: true, null, far));
        var down = TilesOfFirst(Batch(out _, yUp: false, null, far));
        Assert.NotEmpty(up);
        Assert.All(up, tile => Assert.True(tile.Y < DecalBatcher.TilesY / 2));
        // A projection without the Y flip puts the same decal in the mirrored rows.
        Assert.All(down, tile => Assert.True(tile.Y >= DecalBatcher.TilesY / 2));
    }

    [Fact]
    public void BatcherSkipsDecalsTheViewCannotShow()
    {
        var plain = new DecalSettings { Size = new(1, 1, 0.5f) };
        DecalInstance[] hidden =
        [
            Ground(Vector3.Zero, plain with { Enabled = false }),
            Ground(Vector3.Zero, plain with { Blend = 0 }),
            Ground(Vector3.Zero, plain with { Tint = new(1, 1, 1, 0) }),
            Ground(Vector3.Zero, plain with { ReceiveMask = 0 }),
            Ground(new(0, 0, 20)),
            Ground(Vector3.Zero, plain with { FadeEnd = 3 }),
        ];
        Batch(out var count, true, null, hidden);
        Assert.Equal(0, count);
        // A texture the array has no room for skips its decal, as on desktop.
        using var image = new DynamicTexture(2, 2);
        var batcher = Batch(out count, true, (texture, _) => texture is null ? -1 : -2, Ground(Vector3.Zero, plain, new(image)), Ground(Vector3.Zero));
        Assert.Equal(1, count);
        Assert.Equal(-1, batcher.Visible[0].Maps.X);
    }

    [Fact]
    public void ScriptSpawnsAnImpactAndRepaintsAnAuthoredDecal()
    {
        var scene = new Scene();
        scene.Root.Add(new Node("Paint") { Components = new NodeComponents { Decal = new() { Size = new(1, 1, 0.5f) } } });
        var app = new AppServices(null!, scene, null!, () => null!, _ => null, _ => null, _ => null, _ => null, _ => null,
            _ => { }, key => key, null!, null!, _ => null);
        using var paint = new DynamicTexture(2, 2);
        DecalHandle impact = default;
        using var session = new ScriptSession(scene, null!, app, null);
        session.Add(scene.Root, new DecalScript(script =>
        {
            impact = script.App.Decals.Spawn(new DecalMaterial(paint), new(1, 0, 0), Vector3.UnitY, new(0.5f, 0.5f, 0.2f), 1);
            script.App.GetDecal(script.Scene.Root.Find("Paint")!)!.Material = new DecalMaterial(paint);
        }));
        int Visible(out DecalBatcher batcher)
        {
            var decals = new List<DecalInstance>();
            scene.CollectDecals(decals);
            batcher = Batch(out var count, true, (texture, _) => ReferenceEquals(texture, paint) ? 3 : -1, [.. decals]);
            return count;
        }
        Assert.Equal(2, Visible(out var batcher));
        Assert.Equal(3, batcher.Visible[0].Maps.X);
        Assert.Equal(3, batcher.Visible[1].Maps.X);
        Assert.True(scene.Decals.TryGet(impact, out _));
        // The impact expires on the simulation clock; turning decals off hides the authored one too.
        scene.Decals.Update(1);
        Assert.Equal(1, Visible(out _));
        scene.DecalsEnabled = false;
        Assert.Equal(0, Visible(out _));
    }

    private sealed class DecalScript(Action<Behaviour> start) : Behaviour
    {
        public override void Start() => start(this);
    }
}
