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
}
