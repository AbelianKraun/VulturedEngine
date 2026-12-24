using System.Numerics;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

public sealed unsafe partial class PhysicsWorld
{
    /// <summary>The material index PhysX reads as "no triangle here".</summary>
    private const byte HoleMaterial = 127;

    /// <summary>A static body made from a <see cref="Heightfield"/>, which follows its heights and loses and regains triangles as holes are cut and filled.</summary>
    private sealed class Ground(PhysicsWorld world, Heightfield source, PhysicsBody body, PxHeightField* native, float quantum)
    {
        public PxHeightField* Native => native;

        private void Follow(HeightChange change)
        {
            var rect = change.Rect;
            var highest = MathF.Max(MathF.Abs(source.MinHeight), MathF.Abs(source.MaxHeight));
            // Heights are 16-bit steps. New ones past the range, or on ground that was flat, need another step for the whole field.
            var step = (highest * 1.25f + 4) / short.MaxValue;
            if (highest > quantum * short.MaxValue || quantum > step * 2)
            {
                quantum = step;
                rect = new(0, 0, source.Samples, source.Samples);
            }
            Follow(rect);
            Lift(change);
        }

        /// <summary>Takes what rests on rising ground up with it. A heightfield has no inside that would push it out.</summary>
        private void Lift(HeightChange change)
        {
            var min = source.Origin + new Vector2(change.Rect.X - 1, change.Rect.Y - 1) * source.CellSize;
            var max = min + new Vector2(change.Rect.Width + 1, change.Rect.Height + 1) * source.CellSize;
            foreach (var other in world.Bodies)
            {
                if (!other.IsDynamic || other.IsKinematic || Outside(other.Position)) continue;
                var box = PxActor_getWorldBounds((PxActor*)other.Actor, 1);
                var rise = Rise(other.Position, box.minimum.y);
                if (rise > 0) other.SetPose(other.Position + Vector3.UnitY * rise, other.Rotation);
            }
            foreach (var character in world._characters)
            {
                var feet = character.FootPosition;
                if (Outside(feet)) continue;
                var rise = Rise(feet, feet.Y);
                if (rise > 0) character.Lift(rise);
            }

            bool Outside(Vector3 point) => point.X < min.X || point.X > max.X || point.Z < min.Y || point.Z > max.Y;

            float Rise(Vector3 position, float lowest)
            {
                var rise = change.Rise(source, position.X, position.Z);
                var before = source.GetHeight(position.X, position.Z) - rise;
                // What was under the ground is in a tunnel or cellar, and stays.
                return rise <= 0 || position.Y < before ? 0 : MathF.Min(rise, rise - (lowest - before));
            }
        }

        private void Follow(TexelRect cells)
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

        public void Attach()
        {
            source.Holes.Changed += Follow;
            source.HeightsChanged += Follow;
        }

        public void Release()
        {
            source.Holes.Changed -= Follow;
            source.HeightsChanged -= Follow;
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
