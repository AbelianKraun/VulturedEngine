using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

public sealed unsafe partial class PhysicsWorld
{
    /// <summary>The material index PhysX reads as "no triangle here".</summary>
    private const byte HoleMaterial = 127;

    /// <summary>A static body made from a <see cref="Heightfield"/>, which loses and regains its triangles as holes are cut and filled.</summary>
    private sealed class Ground(PhysicsWorld world, Heightfield source, PhysicsBody body, PxHeightField* native, float quantum)
    {
        public PxHeightField* Native => native;

        public void Follow(TexelRect cells)
        {
            // PhysX rows run along X and columns along Z.
            var samples = Quantize(source.Heights, source.Samples, source.Samples, 1, quantum, source.Holes, cells);
            PxShape* shape;
            if (PxRigidActor_getShapes(body.Actor, &shape, 1, 0) != 1) return;
            var geometry = PxHeightFieldGeometry_new(native, default, quantum, source.CellSize, source.CellSize);
            // Off the body and on again: that wakes what rests on ground that is gone, and drops what queries have cached.
            PxRefCounted_acquireReference_mut((PxRefCounted*)shape);
            PxRigidActor_detachShape_mut(body.Actor, shape, true);
            fixed (HeightSample* data = samples)
            {
                var desc = Describe(data, cells.Width, cells.Height);
                PxHeightField_modifySamples_mut(native, cells.Y, cells.X, &desc, false);
            }
            PxShape_setGeometry_mut(shape, (PxGeometry*)&geometry);
            PxRigidActor_attachShape_mut(body.Actor, shape);
            PxShape_release_mut(shape);
            world.BodyVersion++;
        }

        public void Attach() => source.Holes.Changed += Follow;

        public void Release()
        {
            source.Holes.Changed -= Follow;
            PxHeightField_release_mut(native);
        }
    }

    private readonly Dictionary<PhysicsBody, Ground> _grounds = [];

    private static HeightSample[] Quantize(ReadOnlySpan<float> heights, int columns, int rows, float scale, float quantum,
        TerrainHoles? holes, TexelRect rect)
    {
        var samples = new HeightSample[rect.Width * rect.Height];
        for (var x = 0; x < rect.Width; x++)
        for (var z = 0; z < rect.Height; z++)
        {
            ref var sample = ref samples[x * rect.Height + z];
            sample.Height = (short)MathF.Round(heights[(rect.Y + z) * columns + rect.X + x] * scale / quantum);
            if (holes?[rect.X + x, rect.Y + z] == true) sample.Material0 = sample.Material1 = HoleMaterial;
        }
        return samples;
    }

    private static PxHeightFieldDesc Describe(HeightSample* samples, int columns, int rows)
    {
        var desc = PxHeightFieldDesc_new();
        desc.nbRows = (uint)columns;
        desc.nbColumns = (uint)rows;
        desc.format = PxHeightFieldFormat.S16Tm;
        desc.samples.data = samples;
        desc.samples.stride = (uint)sizeof(HeightSample);
        return desc;
    }

    private void ReleaseGround(PhysicsBody body)
    {
        if (_grounds.Remove(body, out var ground)) ground.Release();
    }
}
