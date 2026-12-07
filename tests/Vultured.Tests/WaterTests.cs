using System.Numerics;

namespace Vultured.Tests;

public class WaterTests
{
    [Fact]
    public void Phillips_distributes_energy_along_wind_and_suppresses_small_waves()
    {
        var wind = new Vector2(9, 0);
        Assert.Equal(0f, OceanWaves.Phillips(Vector2.Zero, wind));
        Assert.Equal(0f, OceanWaves.Phillips(Vector2.UnitY, wind));
        Assert.Equal(0f, OceanWaves.Phillips(Vector2.UnitX, Vector2.Zero));
        var peak = OceanWaves.Phillips(new Vector2(0.15f, 0), wind);
        Assert.True(peak > OceanWaves.Phillips(new Vector2(0.01f, 0), wind));
        Assert.True(peak > OceanWaves.Phillips(new Vector2(15, 0), wind));
    }

    [Fact]
    public void Deep_water_dispersion_and_gerstner_height_agree_at_displaced_point()
    {
        Assert.Equal(0, OceanWaves.AngularFrequency(0));
        Assert.Equal(2 * OceanWaves.AngularFrequency(0.5f), OceanWaves.AngularFrequency(2), 5);
        var node = new Node { Components = new() { Water = new() { Shape = WaterShape.Infinite, Waves = WaterWaves.Ocean } } };
        node.Transform.Position = new(0, 3, 0);
        var ocean = node.Runtime.Water!;
        ocean.AdvanceClock(0.6f);
        var rest = new Vector2(1.7f, -2.4f);
        var steepness = WaterBody.GerstnerWaves.Sum(w => new Vector2(w.X, w.Y).Length() * w.Z * OceanWaves.Choppiness);
        Assert.InRange(steepness, 0.6f, 0.95f);
        var d = OceanWaves.Displacement(WaterBody.GerstnerWaves, rest, (float)ocean.Seconds);
        Assert.Equal(3 + d.Y, ocean.GetHeight(rest.X + d.X, rest.Y + d.Z), 4);
    }

    [Fact]
    public void Ripple_propagates_and_damping_removes_wave_energy_at_the_CFL_limit()
    {
        var grid = new RippleGrid(Vector2.Zero, 3.81f);
        var undamped = new RippleGrid(Vector2.Zero, 3.81f);
        var center = grid.ToGrid(Vector2.Zero);
        var impulse = new WaterImpulse(center, 3, 0.025f);
        grid.Impulse(in impulse);
        undamped.Impulse(in impulse);
        var initial = Energy(grid);
        var probe = new Vector2(0.38f, 0);
        Assert.Equal(0f, grid.Height(probe));
        var peak = 0f;
        for (var i = 0; i < 480; i++)
        {
            grid.Step();
            undamped.Step(damping: 1);
            peak = MathF.Max(peak, MathF.Abs(grid.Height(probe)));
        }
        Assert.True(peak > 0.0001f);
        Assert.InRange(Energy(undamped), initial * 0.65, initial * 1.6);
        Assert.InRange(Energy(grid), 0, initial * 0.01);
        Assert.Equal(0f, grid.Height(grid.Origin));
        Assert.Equal(0f, grid.Height(new Vector2(2, 0)));
    }

    [Theory]
    [InlineData(0, 0, 0.5f, 1)]
    [InlineData(0.25, 0.25f, 0.75f, 0.5f)]
    [InlineData(0.5, 0.5f, 0, 0)]
    [InlineData(0.75, 0.75f, 0.25f, 0.5f)]
    [InlineData(1, 0, 0.5f, 1)]
    [InlineData(-0.25, 0.75f, 0.25f, 0.5f)]
    public void Flow_phases_crossfade_to_zero_weight_at_each_wrap(double cycles, float a, float b, float weightB)
    {
        var phases = WaterFlow.Phases(cycles);
        Assert.Equal(new Vector3(a, b, weightB), phases);
    }

    [Fact]
    public void River_height_follows_mesh_and_splash_uses_the_water_surface()
    {
        var mesh = MeshData.Plane(6);
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            var vertex = mesh.Vertices[i];
            var p = vertex.Position;
            mesh.Vertices[i] = vertex with { Position = p with { Y = 4 + p.X * 0.5f } };
        }
        var emitter = new ParticleEmitter(100) { Enabled = false };
        var node = new Node("River");
        node.AddMeshRenderer(new Mesh(null, mesh, MeshUsage.Static));
        node.Components = node.Components! with { Water = new() { Shape = WaterShape.Mesh, Waves = WaterWaves.Flow } };
        var river = node.Runtime.Water!;
        river.SplashEmitter = emitter;
        Assert.Equal(SimulatedSurface.Water, node.MeshRenderer!.DrivenBy);
        Assert.Equal(4.5f, river.GetHeight(1, -2), 5);
        Assert.True(float.IsNaN(river.GetHeight(3.1f, 0)));
        Assert.True(float.IsNaN(river.GetHeight(float.NaN, 0)));

        Assert.True(river.Splash(new Vector3(1, 25, -2), 1, 0.5f));
        Assert.Equal(0, emitter.Count);
        Assert.True(river.Splash(new Vector3(1, 25, -2), 1, -2));
        Assert.Equal(12, emitter.Count);
        Assert.Equal(new Vector3(1, 4.5f, -2), emitter.Position);
        Assert.False(river.Splash(new Vector3(3.1f, 0, 0), 1, 2));
        Assert.Equal(2, river.PendingImpulses.Count);
        foreach (var impulse in river.PendingImpulses) river.Ripples.Impulse(in impulse);
        river.Ripples.Step();
        Assert.True(river.GetHeight(1, -2) < 4.5f);
    }

    [Fact]
    public void Ocean_LOD_rings_preserve_area_and_winding_after_stitching()
    {
        var indexCounts = new uint[OceanGrid.Levels];
        var mesh = OceanGrid.Create(indexCounts);
        var next = 0;
        var doubledArea = 0.0;
        for (var level = 0; level < indexCounts.Length; level++)
        {
            for (; next < indexCounts[level]; next += 3)
            {
                var a = mesh.Vertices[(int)mesh.Indices[next]].Position;
                var b = mesh.Vertices[(int)mesh.Indices[next + 1]].Position;
                var c = mesh.Vertices[(int)mesh.Indices[next + 2]].Position;
                var signedArea = Vector3.Cross(b - a, c - a).Y;
                Assert.True(signedArea > 0);
                doubledArea += signedArea;
            }
            var side = 2 * OceanGrid.HalfWidth * OceanGrid.NearSpacing * (1 << level);
            Assert.Equal(2 * side * side, doubledArea);
        }
    }

    private static double Energy(RippleGrid grid)
    {
        var cells = grid.Cells;
        var energy = 0.0;
        for (var z = 0; z < RippleGrid.Size - 1; z++)
        for (var x = 0; x < RippleGrid.Size - 1; x++)
        {
            var i = z * RippleGrid.Size + x;
            var dx = cells[i + 1].X - cells[i].X;
            var dz = cells[i + RippleGrid.Size].X - cells[i].X;
            energy += cells[i].Y * cells[i].Y + grid.CourantSquared * (dx * dx + dz * dz);
        }
        return 0.5 * energy;
    }
}
