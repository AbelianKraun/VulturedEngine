using System.Numerics;

namespace Vultured.Tests;

public class NormalMatrixTests
{
    private static Matrix4x4 Model(Vector3 scale, Vector3 position) =>
        Matrix4x4.CreateScale(scale)
        * Matrix4x4.CreateFromYawPitchRoll(0.7f, 0.3f, -0.4f)
        * Matrix4x4.CreateTranslation(position);

    [Fact]
    public void Normals_stay_perpendicular_to_surface_under_non_uniform_scale()
    {
        var model = Model(new Vector3(3, 0.5f, 1), new Vector3(4, -2, 9));
        var normal = Vector3.Normalize(new Vector3(1, 1, 0));
        var tangent = Vector3.Normalize(new Vector3(1, -1, 0)); // Lies in the surface the normal describes.

        var worldTangent = Vector3.TransformNormal(tangent, model);
        var worldNormal = Vector3.TransformNormal(normal, NormalMatrix.Compute(model));

        Assert.Equal(0f, Vector3.Dot(worldNormal, worldTangent), 1e-4f);
        // The model matrix itself would not keep them perpendicular.
        Assert.True(MathF.Abs(Vector3.Dot(Vector3.TransformNormal(normal, model), worldTangent)) > 0.1f);
    }

    [Fact]
    public void Uniform_scale_only_changes_normal_length()
    {
        var model = Model(new Vector3(2), new Vector3(1, 2, 3));
        var normal = Vector3.UnitY;

        var viaNormalMatrix = Vector3.Normalize(Vector3.TransformNormal(normal, NormalMatrix.Compute(model)));
        var viaModel = Vector3.Normalize(Vector3.TransformNormal(normal, model));

        Assert.Equal(viaModel, viaNormalMatrix, VectorComparer.Instance);
    }

    [Fact]
    public void Singular_model_gives_finite_matrix()
    {
        var normal = NormalMatrix.Compute(Matrix4x4.CreateScale(1, 0, 1));

        Assert.True(float.IsFinite(normal.M11) && float.IsFinite(normal.M22) && float.IsFinite(normal.M33));
    }

    [Fact]
    public void Object_data_packs_normal_rows_and_keeps_the_model()
    {
        var model = Model(new Vector3(3, 0.5f, 1), new Vector3(4, -2, 9));
        var normal = NormalMatrix.Compute(model);

        var data = ObjectData.From(model);

        Assert.Equal(model, data.Model);
        Assert.Equal(new Vector4(normal.M21, normal.M22, normal.M23, 0), data.NormalRow1);
        Assert.Equal(208, System.Runtime.CompilerServices.Unsafe.SizeOf<ObjectData>());
    }
}

public class DrawBatchingTests
{
    private static List<DrawBatch<string>> Build(string[] items, int firstInstance = 0)
    {
        var batches = new List<DrawBatch<string>>();
        DrawBatching.Build<string>(items, static (a, b) => a == b, batches, firstInstance);
        return batches;
    }

    [Fact]
    public void Empty_input_gives_no_batches() => Assert.Empty(Build([]));

    [Fact]
    public void Consecutive_equal_items_become_one_batch()
    {
        var batches = Build(["a", "a", "a", "b", "c", "c"]);

        Assert.Equal(
            [new DrawBatch<string>("a", 0, 3), new DrawBatch<string>("b", 3, 1), new DrawBatch<string>("c", 4, 2)],
            batches);
    }

    [Fact]
    public void Non_adjacent_duplicates_stay_separate_to_keep_draw_order()
    {
        var batches = Build(["a", "b", "a"]);

        Assert.Equal(3, batches.Count);
    }

    [Fact]
    public void First_instance_offsets_every_batch()
    {
        var batches = Build(["a", "a", "b"], firstInstance: 10);

        Assert.Equal([10, 12], batches.Select(b => b.FirstInstance));
        Assert.Equal([2, 1], batches.Select(b => b.InstanceCount));
    }

    [Fact]
    public void Batches_cover_every_item_exactly_once()
    {
        var items = new[] { "a", "a", "b", "b", "b", "a", "c" };

        var batches = Build(items);

        Assert.Equal(items.Length, batches.Sum(b => b.InstanceCount));
        var expectedStart = 0;
        foreach (var batch in batches)
        {
            Assert.Equal(expectedStart, batch.FirstInstance);
            expectedStart += batch.InstanceCount;
        }
    }
}
