using System.Diagnostics;
using System.Numerics;
using Vultured.Physics;

namespace Vultured;

public sealed partial class Scene
{
    private readonly FixedTimestep _fluidClock = new(1f / 60f, maxStepsPerFrame: 3);
    private readonly List<FluidVolume> _fluidVolumes = [];
    // Collider poses at the last and at the current collection, for the velocity of bodies moved by their node.
    private Dictionary<(Node, int), (Vector3 Position, Quaternion Rotation)> _colliderPoses = [], _previousColliderPoses = [];
    private float _colliderSeconds;
    private Heightfield? _fluidTerrain;
    // Impulses the volumes stepped so far gave each collider's body this step, two slots per collider.
    private Vector3[] _bodyImpulses = [];
    // Wall time of the last two fluid steps, and the fluid steps and their wall time since the last UpdateFluids.
    private double _fluidStepSeconds, _previousFluidStepSeconds, _fluidFrameSeconds;
    private int _fluidFrameSteps;
    private FluidCollider[] _fluidColliders = new FluidCollider[16];
    private int _fluidColliderCount;
    private static readonly FluidSceneSettings DefaultFluids = new();
    private FluidSceneSettings? _checkedFluids;
    private bool _fluidsValid;

    /// <summary>How the scene steps its Fluid components: on or off, substeps, iterations, gravity and the particle cap.</summary>
    public FluidSceneSettings Fluids { get; set; } = new();

    /// <summary>
    /// The rigid body behind a node with a Physics body, set while a <see cref="SceneRuntime"/> runs, so liquid pushes
    /// dynamic bodies. Without it every body is a static or kinematic collider that moves with its node.
    /// </summary>
    internal Func<Node, IFluidBody?>? FluidBodies { get; set; }

    /// <summary>True when the last <see cref="UpdateFluids"/> found a visible Fluid component.</summary>
    internal bool HasFluids => _fluidVolumes.Count > 0;

    /// <summary>The visible Fluid components the last <see cref="UpdateFluids"/> found, in hierarchy order.</summary>
    internal IReadOnlyList<FluidVolume> FluidVolumes => _fluidVolumes;

    /// <summary>
    /// Set while a <see cref="SceneRuntime"/> with physics runs: the liquid then steps from
    /// <see cref="StepFluidsWithPhysics"/> right after each physics step, so every push it gives a body lands on the next
    /// physics step, and <see cref="UpdateFluids"/> only takes up the volumes and their settings.
    /// </summary>
    internal bool FluidsFollowPhysics { get; set; }

    /// <summary>
    /// Advances every visible Fluid component by <paramref name="deltaSeconds"/> in fixed steps of 1/60 s, colliding
    /// with the visible, non-trigger Physics bodies on each volume's collision layers and with <paramref name="terrain"/>
    /// when given. A delta of 0 only takes up changed settings, which keeps the Fill boxes in place in the editor.
    /// </summary>
    public void UpdateFluids(float deltaSeconds, Heightfield? terrain = null)
    {
        _fluidVolumes.Clear();
        CollectFluids(Root);
        var settings = CheckedFluids();
        var budget = settings.MaxParticles;
        foreach (var volume in _fluidVolumes)
        {
            volume.Budget = budget;
            budget = Math.Max(0, budget - Math.Min(volume.Count, volume.Budget));
        }
        _fluidTerrain = terrain;
        if (_fluidVolumes.Count == 0) _colliderPoses.Clear();
        else if (settings.Enabled && deltaSeconds > 0 && !FluidsFollowPhysics) Advance(deltaSeconds, settings);
        FluidFrameMilliseconds = _fluidFrameSeconds * 1000;
        _fluidFrameSeconds = 0;
        _fluidFrameSteps = 0;
    }

    private void Advance(float deltaSeconds, FluidSceneSettings settings)
    {
        _colliderSeconds += deltaSeconds;
        var steps = _fluidClock.Advance(deltaSeconds);
        if (steps == 0) return;
        CollectFluidColliders(_colliderSeconds, _fluidTerrain);
        _colliderSeconds = 0;
        for (var step = 0; step < steps; step++)
            if (!StepFluids(settings))
            {
                _fluidClock.Reset();
                return;
            }
    }

    /// <summary>One physics step of <paramref name="seconds"/> has run: steps the liquid the fixed steps it covers.</summary>
    internal void StepFluidsWithPhysics(float seconds)
    {
        var settings = CheckedFluids();
        if (_fluidVolumes.Count == 0 || !settings.Enabled) return;
        _colliderSeconds += seconds;
        var steps = _fluidClock.Advance(seconds);
        if (steps == 0) return;
        CollectFluidColliders(_colliderSeconds, _fluidTerrain);
        _colliderSeconds = 0;
        for (var step = 0; step < steps; step++)
            if (!StepFluids(settings))
                foreach (var volume in _fluidVolumes)
                    volume.Hold();
    }

    /// <summary>Wall time in milliseconds the fluid steps of the last frame took, set by <see cref="UpdateFluids"/>.</summary>
    internal double FluidFrameMilliseconds { get; private set; }

    /// <summary>
    /// Set by an <see cref="Application"/> that runs in real time: after the frame's first step, a step that would take
    /// the frame's fluid wall time past half a fixed step is dropped, so liquid that cannot keep up runs slower instead of
    /// lengthening the frame, which would only ask for more steps. Off by default, and in deterministic runs, so a given
    /// delta always advances the liquid by the same steps however long they take.
    /// </summary>
    internal bool FluidsHoldFrameRate { get; set; }

    // A step is expected to cost the cheaper of the last two, so a one-off stall such as a garbage collection drops nothing.
    private bool StepFluids(FluidSceneSettings settings)
    {
        var expected = Math.Min(_fluidStepSeconds, _previousFluidStepSeconds);
        if (FluidsHoldFrameRate && _fluidFrameSteps > 0 && _fluidFrameSeconds + expected > _fluidClock.StepSeconds / 2) return false;
        var start = Stopwatch.GetTimestamp();
        if (_bodyImpulses.Length < _fluidColliderCount * 2) _bodyImpulses = new Vector3[_fluidColliders.Length * 2];
        var impulses = _bodyImpulses.AsSpan(0, _fluidColliderCount * 2);
        impulses.Clear();
        foreach (var volume in _fluidVolumes)
            volume.Step(_fluidClock.StepSeconds, settings, _fluidColliders, _fluidColliderCount, impulses);
        _previousFluidStepSeconds = _fluidStepSeconds;
        _fluidStepSeconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        _fluidFrameSeconds += _fluidStepSeconds;
        _fluidFrameSteps++;
        return true;
    }

    // Settings loaded from a file or assigned by a script are not validated until here: invalid ones fall back to the defaults.
    private FluidSceneSettings CheckedFluids()
    {
        if (!ReferenceEquals(Fluids, _checkedFluids))
        {
            _checkedFluids = Fluids;
            try
            {
                Fluids.Validate();
                _fluidsValid = true;
            }
            catch (ArgumentException error)
            {
                _fluidsValid = false;
                Log.Warning($"Scene fluids use the defaults: {error.Message}");
            }
        }
        return _fluidsValid ? Fluids : DefaultFluids;
    }

    private void CollectFluids(Node node)
    {
        if (!node.Visible) return;
        if (node.Components?.Fluid is not null && node.Runtime.Fluid is { } volume && volume.Refresh()) _fluidVolumes.Add(volume);
        foreach (var child in node.Children) CollectFluids(child);
    }

    private void CollectFluidColliders(float frameSeconds, Heightfield? terrain)
    {
        _fluidColliderCount = 0;
        (_previousColliderPoses, _colliderPoses) = (_colliderPoses, _previousColliderPoses);
        _colliderPoses.Clear();
        if (terrain is not null)
            AddFluidCollider(new FluidCollider
            {
                Shape = FluidColliderShape.Heightfield, Terrain = terrain, Rotation = Quaternion.Identity, LayerBit = uint.MaxValue,
                Bounds = new Aabb(new Vector3(terrain.Origin.X, float.MinValue, terrain.Origin.Y),
                    new Vector3(terrain.Origin.X + terrain.WorldSize, terrain.MaxHeight, terrain.Origin.Y + terrain.WorldSize)),
            });
        CollectFluidColliders(Root, frameSeconds);
    }

    private void CollectFluidColliders(Node node, float frameSeconds)
    {
        if (!node.Visible) return;
        if (node.Components?.Body is { } settings)
        {
            // A dynamic body's node shows a pose interpolated between physics steps; the liquid meets the body where it is.
            var body = FluidBodies?.Invoke(node) is { IsDynamic: true, IsKinematic: false, IsDestroyed: false } dynamic ? dynamic : null;
            var bodyScale = body is not null && Matrix4x4.Decompose(node.WorldMatrix, out var grown, out _, out _) ? grown : Vector3.One;
            foreach (var part in CompoundShapes.Of(node))
            {
                if (part.Settings is not { Enabled: true, IsTrigger: false } || !Matrix4x4.Decompose(part.Node.WorldMatrix, out var scale, out var rotation, out var origin)) continue;
                if (body is not null)
                {
                    if (CompoundShapes.TryPose(part.Node, part.ToBody, bodyScale, out var pose) is not null) continue;
                    (origin, rotation) = (body.Position + Vector3.Transform(pose.Position, body.Rotation), body.Rotation * pose.Rotation);
                }
                var solid = TryFluidShape(part.Node, part.Settings, settings.Layer, scale, rotation, origin, out var collider);
                var key = (part.Node, part.Index);
                var (linear, angular) = body is not null
                    ? (body.LinearVelocity + Vector3.Cross(body.AngularVelocity, collider.Position - body.Position), body.AngularVelocity)
                    : PoseVelocity(key, collider.Position, collider.Rotation, frameSeconds);
                _colliderPoses[key] = (collider.Position, collider.Rotation);
                if (solid) AddFluidCollider(collider with { LinearVelocity = linear, AngularVelocity = angular, Body = body });
            }
        }
        foreach (var child in node.Children) CollectFluidColliders(child, frameSeconds);
    }

    /// <summary>One solid shape of a body on a node with the given pose, at rest. False when it has no extent.</summary>
    internal static bool TryFluidShape(Node node, ColliderSettings settings, int bodyLayer, Vector3 scale, Quaternion rotation, Vector3 origin, out FluidCollider collider)
    {
        var extent = Vector3.Abs(scale);
        var radius = settings.Radius * ColliderFit.RadiusScale(settings.Shape, extent);
        var shapeRotation = Quaternion.Normalize(rotation * settings.OffsetRotation);
        var center = origin + Vector3.Transform(settings.Offset * scale, rotation);
        var (shape, size) = settings.Shape switch
        {
            BodyShape.Sphere => (FluidColliderShape.Sphere, new Vector3(radius, 0, 0)),
            BodyShape.Capsule => (FluidColliderShape.Capsule, new Vector3(radius, MathF.Max(0, settings.Height * extent.Y / 2 - radius), 0)),
            BodyShape.Box => (FluidColliderShape.Box, settings.BoxSize * extent / 2),
            _ => MeshBox(node, extent, ref center, shapeRotation),
        };
        collider = new FluidCollider
        {
            Shape = shape, Position = center, Rotation = shapeRotation, Size = size,
            LayerBit = PhysicsLayers.Bit(Math.Clamp(settings.Layer ?? bodyLayer, 0, PhysicsLayers.Count - 1)),
            Bounds = FluidCollider.BoundsOf(shape, center, shapeRotation, size),
        };
        return size != Vector3.Zero;
    }

    // Convex and triangle meshes collide as the box around the mesh, oriented with the node.
    private static (FluidColliderShape, Vector3) MeshBox(Node node, Vector3 extent, ref Vector3 center, Quaternion rotation)
    {
#if VULTURED_BROWSER
        return (FluidColliderShape.Box, Vector3.Zero);
#else
        if (node.MeshRenderer?.Mesh?.LocalBox is not { IsEmpty: false } box) return (FluidColliderShape.Box, Vector3.Zero);
        center += Vector3.Transform(box.Center * extent, rotation);
        return (FluidColliderShape.Box, box.Extents * extent);
#endif
    }

    private (Vector3, Vector3) PoseVelocity((Node, int) shape, Vector3 position, Quaternion rotation, float seconds)
    {
        if (!_previousColliderPoses.TryGetValue(shape, out var previous)) return (Vector3.Zero, Vector3.Zero);
        var linear = (position - previous.Position) / seconds;
        var turn = Quaternion.Normalize(rotation * Quaternion.Conjugate(previous.Rotation));
        if (turn.W < 0) turn = -turn;
        var sine = new Vector3(turn.X, turn.Y, turn.Z).Length();
        var angle = 2 * MathF.Atan2(sine, turn.W);
        var angular = sine > 1e-6f ? new Vector3(turn.X, turn.Y, turn.Z) / sine * (angle / seconds) : Vector3.Zero;
        return (linear, angular);
    }

    private void AddFluidCollider(in FluidCollider collider)
    {
        if (_fluidColliderCount == _fluidColliders.Length) Array.Resize(ref _fluidColliders, _fluidColliders.Length * 2);
        _fluidColliders[_fluidColliderCount++] = collider;
    }
}
