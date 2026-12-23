using System.Numerics;

namespace Vultured.Tests;

public class LocalShadowTests
{
    [Fact]
    public void Budget_prefers_intensity_and_distance_and_breaks_ties_by_scene_order()
    {
        ShadowCandidate[] lights =
        [
            Light(8, 24),
            Light(2, 4),
            Light(3, 18),
            Light(-3, 18),
            Light(1, 200) with { Casts = false },
            Light(1, 0),
            Light(1, 100) with { Range = 0 },
        ];
        Span<int> selected = stackalloc int[2];
        Assert.Equal(2, LocalShadowMath.Select(lights, Vector3.Zero, 60, selected));
        Assert.Equal(new[] { 2, 3 }, selected.ToArray());
        Assert.Equal(2, LocalShadowMath.Select(lights, new Vector3(8, 0, 0), 60, selected));
        Assert.Equal(new[] { 0, 2 }, selected.ToArray());
        Assert.Equal(0, LocalShadowMath.Select(lights, Vector3.Zero, 60, Span<int>.Empty));
    }

    [Fact]
    public void Selection_fills_the_budget_and_accounts_for_overlap_with_fade_distance()
    {
        ShadowCandidate[] lights = [Light(14, 100), Light(15.1f, 200), .. Enumerable.Repeat(Light(1, 1), 8)];
        Span<int> selected = stackalloc int[4];
        Assert.Equal(4, LocalShadowMath.Select(lights, Vector3.Zero, 5, selected));
        Assert.Equal(new[] { 2, 3, 4, 5 }, selected.ToArray());
        Assert.Equal(1, LocalShadowMath.Select(lights.AsSpan(0, 2), Vector3.Zero, 5, selected));
        Assert.Equal(0, selected[0]);
        Assert.Equal(0, LocalShadowMath.Select(lights, Vector3.Zero, 0, selected));
    }

    [Fact]
    public void Cube_faces_center_their_axis_and_map_vulkan_depth_and_up()
    {
        var position = new Vector3(4, 2, -3);
        Vector3[] axes = [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ];
        for (var face = 0; face < axes.Length; face++)
        {
            var axis = axes[face];
            var up = face switch { 2 => -Vector3.UnitZ, 3 => Vector3.UnitZ, _ => Vector3.UnitY };
            var matrix = LocalShadowMath.FaceMatrix(position, 0.05f, 12, face);
            var near = Project(position + axis * 0.05f, matrix);
            var far = Project(position + axis * 12, matrix);
            Assert.InRange(Math.Abs(near.Z), 0, 0.00002f);
            Assert.InRange(far.Z, 0.99999f, 1.00001f);
            Assert.InRange(Math.Abs(far.X) + Math.Abs(far.Y), 0, 0.00001f);
            Assert.InRange(Project(position + axis * 2 + up * 2, matrix).Y, -1.00001f, -0.99999f);
            Assert.False(new Frustum(matrix).Contains(position - axis));
        }
    }

    [Fact]
    public void Adjacent_faces_meet_at_the_same_depth()
    {
        var p = new Vector3(3, 0, 3);
        var x = Project(p, LocalShadowMath.FaceMatrix(Vector3.Zero, 0.05f, 8, 0));
        var z = Project(p, LocalShadowMath.FaceMatrix(Vector3.Zero, 0.05f, 8, 4));
        Assert.InRange(x.X, 0.99999f, 1.00001f);
        Assert.InRange(z.X, -1.00001f, -0.99999f);
        Assert.Equal(x.Z, z.Z, 5);
    }

    [Fact]
    public void Cache_reuses_static_depth_and_invalidates_changed_projection_or_casters()
    {
        var cache = new ShadowCache();
        var projection = new LocalShadowProjection(Matrix4x4.Identity, 256);
        var caster = new ShadowCaster(null, Matrix4x4.Identity);
        ShadowCaster[] casters = [caster];

        Assert.True(cache.Update(projection, null, casters));
        Assert.False(cache.Update(projection, null, casters));
        Assert.True(cache.Update(projection = projection with { View = Matrix4x4.CreateTranslation(0, 1, 0) }, null, casters));
        Assert.True(cache.Update(projection = projection with { Resolution = 512 }, null, casters));
        Assert.True(cache.Update(projection, null, [caster with { Transform = Matrix4x4.CreateTranslation(1, 0, 0) }]));
        Assert.True(cache.Update(projection, null, [caster with { MeshVersion = 2 }]));
        Assert.True(cache.Update(projection, null, [caster with { PoseVersion = 3 }]));
        Assert.True(cache.Update(projection, null, [caster with { MaskVersion = 4, Cutoff = 0.5f }]));
        // A cutout whose texture scrolls casts a moving shadow; one that stands still keeps its map.
        ShadowCaster[] Cutout(float offset) => [caster with { Cutoff = 0.5f, Mapping = TextureMapping.Pack(new UvTransform { Offset = new(offset, 0) }, null, TextureProjection.Uv, 1, 4, 0) }];
        Assert.True(cache.Update(projection, null, Cutout(0)));
        Assert.True(cache.Update(projection, null, Cutout(0.25f)));
        Assert.False(cache.Update(projection, null, Cutout(0.25f)));
        Assert.True(cache.Update(projection, null, []));
        Assert.False(cache.Update(projection, null, []));
        Assert.True(cache.Update(projection, null, [], animatedShader: true));

        cache.Clear();
        Assert.True(cache.Update(projection, null, []));
    }

    [Fact]
    public void Nearby_caster_range_includes_its_radius_and_excludes_distant_motion()
    {
        var cache = new ShadowCache();
        var projection = new LocalShadowProjection(Matrix4x4.Identity, 256);
        Assert.True(cache.Update(projection, null, []));
        Assert.False(LocalShadowMath.Intersects(Vector3.Zero, 10, new BoundingSphere(new(13, 0, 0), 2)));
        Assert.False(cache.Update(projection, null, []));
        Assert.True(LocalShadowMath.Intersects(Vector3.Zero, 10, new BoundingSphere(new(11, 0, 0), 2)));
        Assert.True(cache.Update(projection, null, [new ShadowCaster(null, Matrix4x4.CreateTranslation(11, 0, 0))]));
        Assert.True(cache.Update(projection, null, []));
    }

    private static ShadowCandidate Light(float x, float intensity) =>
        new(new Vector3(x, 0, 0), 10, new Vector3(intensity), Casts: true);

    private static Vector3 Project(Vector3 point, Matrix4x4 matrix)
    {
        var clip = Vector4.Transform(new Vector4(point, 1), matrix);
        return new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
    }
}
