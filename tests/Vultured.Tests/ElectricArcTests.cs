using System.Numerics;
using System.Runtime.InteropServices;
using Vultured.Splines;

namespace Vultured.Tests;

public sealed class ElectricArcTests
{
    [Fact]
    public void Segment_tracks_a_named_endpoint_and_local_offset_without_changing_the_noise_until_refresh()
    {
        var scene = new Scene();
        var parent = scene.Root.Add(new Node("Parent"));
        parent.Transform.Position = new(3, 5, 2);
        parent.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.2f);
        var arc = parent.Add(new Node("Arc") { ElectricArc = new() { EndNode = "Terminal", EndNodeOffset = Vector3.UnitZ } });
        var end = scene.Root.Add(new Node("Terminal"));
        end.Transform.Position = new(-1, 2, 4);
        var prepared = scene.PrepareElectricArc(arc, 0)!.Value;
        var state = prepared.State;

        var start = arc.WorldMatrix.Translation;
        var finish = Vector3.Transform(Vector3.UnitZ, end.WorldMatrix);
        Assert.Equal(ElectricArcState.MainSegments, state.Segments.Count);
        Assert.Equal(start, state.Segments[0].Start);
        Assert.Equal(finish, state.End);
        var first = state.Segments[0];
        var color = state.Color(prepared.Settings);
        scene.PrepareElectricArc(arc, 0.01f);
        Assert.Equal(first, state.Segments[0]);

        end.Transform.Position += Vector3.UnitX;
        scene.PrepareElectricArc(arc, 0.01f);
        Assert.Equal(color, state.Color(prepared.Settings));
        Assert.Equal(finish + Vector3.UnitX, state.End);
        var moved = state.Segments[0];
        scene.PrepareElectricArc(arc, 0.08f);
        Assert.NotEqual(moved, state.Segments[0]);

        arc.ElectricArc = arc.ElectricArc! with { EndNode = null, EndOffset = Vector3.UnitX * 3, Jaggedness = 0 };
        scene.PrepareElectricArc(arc, 0);
        Assert.Equal(Vector3.Transform(Vector3.UnitX * 3, arc.WorldMatrix), state.End);
        AssertNear(Vector3.Lerp(start, state.End, 0.5f), state.Segments[15].End);
    }

    [Theory]
    [InlineData(false, 0f, 1f)]
    [InlineData(true, 0.2f, 0.76f)]
    [InlineData(true, 0f, 1f)]
    public void Spline_endpoints_and_branch_roots_lie_on_curve_and_jitter_is_bounded(bool closed, float from, float to)
    {
        var scene = new Scene();
        var path = scene.Root.Add(new Node("Cable"));
        path.Transform.Position = new(5, 2, -3);
        path.Transform.Scale = new(2, 0.75f, 1.5f);
        path.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f);
        var settings = Path(closed);
        path.Components = new() { Path = settings };
        var owner = closed ? scene.Root.Add(new Node("Emitter")) : path;
        owner.ElectricArc = new()
        {
            Mode = ElectricArcMode.Path, PathNode = closed ? path.Id.ToString() : null, PathStart = from, PathEnd = to,
            BranchCount = 3, Jaggedness = 0.09f,
        };
        var arc = scene.PrepareElectricArc(owner, 0)!.Value;
        var curve = ScenePaths.Curve(settings);
        var samples = new (Vector3 Position, Vector3 Tangent)[33];
        var length = 0f;
        var centroid = Vector3.Zero;
        for (var i = 0; i < samples.Length; i++)
        {
            var parameter = curve.DistanceToParameter(curve.Length * float.Lerp(from, to, i / 32f));
            var position = Vector3.Transform(curve.GetPosition(parameter), path.WorldMatrix);
            samples[i] = (position, Vector3.Normalize(Vector3.TransformNormal(curve.GetTangent(parameter), path.WorldMatrix)));
            if (i == 0) continue;
            var distance = Vector3.Distance(position, samples[i - 1].Position);
            length += distance;
            centroid += (position + samples[i - 1].Position) * (distance / 2);
        }

        Assert.Equal(56, arc.State.Segments.Count);
        AssertNear(samples[0].Position, arc.State.Segments[0].Start);
        AssertNear(samples[^1].Position, arc.State.End);
        for (var i = 1; i < samples.Length - 1; i++)
        {
            var jitter = arc.State.Segments[i - 1].End - samples[i].Position;
            Assert.InRange(jitter.Length(), 0, length * arc.Settings.Jaggedness + 0.0001f);
            Assert.InRange(Vector3.Dot(jitter, samples[i].Tangent), -0.0001f, 0.0001f);
        }
        for (var branch = 0; branch < 3; branch++)
        {
            var index = (branch + 1) * 8;
            AssertNear(samples[index].Position, arc.State.Segments[32 + branch * 8].Start);
            Assert.Equal(arc.State.Segments[index - 1].End, arc.State.Segments[32 + branch * 8].Start);
        }
        AssertNear(centroid / length, arc.State.Light(arc.Settings).Position);
        Assert.Equal(Math.Max(arc.Settings.LightRange, length / 2), arc.State.Light(arc.Settings).Range);

        owner.ElectricArc = owner.ElectricArc! with { BranchProbability = 0 };
        Assert.Equal(32, scene.GetElectricArcSegmentCount(owner));
        owner.ElectricArc = owner.ElectricArc! with { PathStart = to };
        Assert.Equal(0, scene.GetElectricArcSegmentCount(owner));
    }

    [Theory]
    [InlineData("electricArcs")]
    [InlineData("ElectricArcs")]
    public void Legacy_arcs_are_migrated_with_linked_offsets_and_world_endpoints(string property)
    {
        const string start = "fc06b731-cb17-4ca7-9e21-54ed789aa291";
        const string end = "cb656038-02df-4981-9c05-0deafcdd75f5";
        var scene = Load($$"""
            {
              "version": 1,
              "root": { "name": "Root", "children": [
                { "id": "{{start}}", "name": "Start", "position": { "x": 1, "y": 2 } },
                { "id": "{{end}}", "name": "End", "position": { "x": 6, "y": 2 } }
              ] },
              "{{property}}": [
                { "start": { "z": 1 }, "end": { "y": 1 }, "startNode": "{{start}}", "endNode": "{{end}}",
                  "color": { "x": 0.7, "y": 0.2, "z": 1 }, "width": 0.06, "intensity": 8, "lightRange": 4,
                  "refreshSeconds": 0.12, "sparks": true, "layerMask": 7, "seed": 31 },
                { "start": { "z": 1 }, "end": { "y": 4 }, "startNode": "{{start}}", "width": 0.03 },
                { "start": { "x": 9 }, "end": { "x": 10 }, "width": 0.03 }
              ]
            }
            """);
        var first = scene.Root.Find("Electric arc 1")!;
        var second = scene.Root.Find("Electric arc 2")!;
        var third = scene.Root.Find("Electric arc 3")!;
        Assert.Same(scene.Root.Find("Start"), first.Parent);
        Assert.Equal(end, first.ElectricArc!.EndNode);
        Assert.Equal(31, first.ElectricArc.Seed);
        Assert.True(first.ElectricArc.Sparks);
        Assert.Equal(7u, first.ElectricArc.LayerMask);
        var linked = scene.PrepareElectricArc(first, 0)!.Value.State;
        Assert.Equal(new Vector3(1, 2, 1), linked.Segments[0].Start);
        Assert.Equal(new Vector3(6, 3, 0), linked.End);
        first.Parent!.Transform.Position += Vector3.UnitX;
        var unlinkedEnd = scene.PrepareElectricArc(second, 0)!.Value.State;
        Assert.Equal(new Vector3(2, 2, 1), unlinkedEnd.Segments[0].Start);
        Assert.Equal(Vector3.UnitY * 4, unlinkedEnd.End);
        Assert.Equal(Vector3.UnitX * 10, scene.PrepareElectricArc(third, 0)!.Value.State.End);
        var migrated = SceneSerializer.Save(scene);
        Assert.DoesNotContain("\"electricArcs\"", migrated, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(migrated, SceneSerializer.Save(Load(migrated)));
    }

    [Fact]
    public void All_arc_fields_round_trip()
    {
        var scene = new Scene();
        var owner = scene.Root.Add(new Node("Arc"));
        owner.Components = new() { Path = Path(true) };
        owner.ElectricArc = new()
        {
            Mode = ElectricArcMode.Path, EndNode = "Alternate end", EndOffset = new(3, 2, 1), EndNodeOffset = new(1, 2, 3),
            PathNode = owner.Id.ToString(), PathStart = 0.1f, PathEnd = 0.8f,
            Color = new(2, 1, 0.5f), Width = 0.05f, Intensity = 4, LightRange = 1.5f, RefreshSeconds = 0.2f,
            Sparks = true, LayerMask = 7, Seed = -240, BranchCount = 5, BranchProbability = 0.75f, Jaggedness = 0.26f,
        };
        var copy = Load(SceneSerializer.Save(scene));
        var loaded = copy.Root.Find(owner.Name)!;
        Assert.Equal(owner.ElectricArc, loaded.ElectricArc);
        Assert.Equal(scene.PrepareElectricArc(owner, 0)!.Value.State.Segments,
            copy.PrepareElectricArc(loaded, 0)!.Value.State.Segments);
    }

    [Fact]
    public void Behaviour_edits_reach_renderer_instances_and_layer_counts_in_the_same_frame()
    {
        var scene = new Scene();
        var owner = scene.Root.Add(new Node("Arc")
        {
            Components = new() { Path = Path(false) },
        });
        using var session = new ScriptSession(scene, null!, null!, null);
        session.Add(owner, new ChangeDischarge());
        Assert.Equal(32, scene.GetElectricArcSegmentCount(owner));

        var time = new Time();
        session.Update(time);
        Assert.Equal(48, scene.GetElectricArcSegmentCount(owner));

        var arcs = new List<ElectricArcInstance>();
        scene.CollectElectricArcs(arcs, 0);
        Span<Renderer.ElectricInstance> rendered = stackalloc Renderer.ElectricInstance[128];
        Assert.Equal(0, Renderer.PackElectricity(rendered, CollectionsMarshal.AsSpan(arcs), 1, 0));
        Assert.Equal(58, Renderer.PackElectricity(rendered, CollectionsMarshal.AsSpan(arcs), 2, 0));
        var curve = ScenePaths.Curve(owner.Components!.Path!);
        var start = curve.GetPositionAtDistance(curve.Length * 0.25f);
        AssertNear(start, new Vector3(rendered[0].StartWidth.X, rendered[0].StartWidth.Y, rendered[0].StartWidth.Z));

        session.Update(time);
        arcs.Clear();
        scene.CollectElectricArcs(arcs, 0);
        Assert.Equal(0, scene.GetElectricArcSegmentCount(owner));
        Assert.Equal(0, Renderer.PackElectricity(rendered, CollectionsMarshal.AsSpan(arcs), 2, 0));
        Assert.NotNull(owner.Components.Path);
    }

    private sealed class ChangeDischarge : Behaviour
    {
        public override void Start() => Node.ElectricArc = new();

        public override void Update(Time time) =>
            Node.ElectricArc = Node.ElectricArc!.Mode == ElectricArcMode.Segment
                ? Node.ElectricArc with
                {
                    Mode = ElectricArcMode.Path, PathStart = 0.25f, PathEnd = 0.75f,
                    BranchCount = 2, Sparks = true, LayerMask = 2,
                }
                : null;
    }

    private static PathSettings Path(bool closed) => new()
    {
        Closed = closed,
        Points = [new(new(0, 0, 0)), new(new(2, 1, -3)), new(new(4, -1, 0)), new(new(3, 0.5f, 3))],
    };

    private static Scene Load(string json) => SceneSerializer.Load(json, _ => null, _ => null);

    private static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.InRange(Vector3.Distance(expected, actual), 0, 0.0001f);
}
