using System.Numerics;
using Vultured.Physics;

namespace Vultured;

public sealed partial class Scene
{
    private readonly FixedTimestep _fluidClock = new(1f / 60f, maxStepsPerFrame: 3);
    private readonly List<FluidVolume> _fluidVolumes = [];
    // Collider poses at the last and at the current collection, for the velocity of bodies moved by their node.
    private Dictionary<Node, (Vector3 Position, Quaternion Rotation)> _colliderPoses = [], _previousColliderPoses = [];
    private float _colliderSeconds;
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
        if (_fluidVolumes.Count == 0 || !settings.Enabled || !(deltaSeconds > 0))
        {
            if (_fluidVolumes.Count == 0) _colliderPoses.Clear();
            return;
        }
        _colliderSeconds += deltaSeconds;
        var steps = _fluidClock.Advance(deltaSeconds);
        if (steps == 0) return;
        CollectFluidColliders(_colliderSeconds, terrain);
        _colliderSeconds = 0;
        for (var step = 0; step < steps; step++)
            foreach (var volume in _fluidVolumes)
                volume.Step(_fluidClock.StepSeconds, settings, _fluidColliders, _fluidColliderCount);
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
        if (node.Components?.Body is { IsTrigger: false } settings && Matrix4x4.Decompose(node.WorldMatrix, out var scale, out var rotation, out var origin))
        {
            var extent = Vector3.Abs(scale);
            var radius = settings.Radius * (settings.Shape == BodyShape.Capsule ? MathF.Max(extent.X, extent.Z) : MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z)));
            var shapeRotation = Quaternion.Normalize(rotation * settings.OffsetRotation);
            var center = origin + Vector3.Transform(settings.Offset * scale, rotation);
            var (shape, size) = settings.Shape switch
            {
                BodyShape.Sphere => (FluidColliderShape.Sphere, new Vector3(radius, 0, 0)),
                BodyShape.Capsule => (FluidColliderShape.Capsule, new Vector3(radius, MathF.Max(0, settings.Height * extent.Y / 2 - radius), 0)),
                BodyShape.Box => (FluidColliderShape.Box, settings.BoxSize * extent / 2),
                _ => MeshBox(node, extent, ref center, shapeRotation),
            };
            var body = FluidBodies?.Invoke(node) is { IsDynamic: true, IsKinematic: false, IsDestroyed: false } dynamic ? dynamic : null;
            var (linear, angular) = body is not null ? (body.LinearVelocity, body.AngularVelocity) : PoseVelocity(node, center, shapeRotation, frameSeconds);
            _colliderPoses[node] = (center, shapeRotation);
            if (size != Vector3.Zero)
                AddFluidCollider(new FluidCollider
                {
                    Shape = shape, Position = center, Rotation = shapeRotation, Size = size, LinearVelocity = linear, AngularVelocity = angular,
                    LayerBit = PhysicsLayers.Bit(Math.Clamp(settings.Layer, 0, PhysicsLayers.Count - 1)),
                    Body = body, Bounds = Bounds(shape, center, shapeRotation, size),
                });
        }
        foreach (var child in node.Children) CollectFluidColliders(child, frameSeconds);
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

    private (Vector3, Vector3) PoseVelocity(Node node, Vector3 position, Quaternion rotation, float seconds)
    {
        if (!_previousColliderPoses.TryGetValue(node, out var previous)) return (Vector3.Zero, Vector3.Zero);
        var linear = (position - previous.Position) / seconds;
        var turn = Quaternion.Normalize(rotation * Quaternion.Conjugate(previous.Rotation));
        if (turn.W < 0) turn = -turn;
        var sine = new Vector3(turn.X, turn.Y, turn.Z).Length();
        var angle = 2 * MathF.Atan2(sine, turn.W);
        var angular = sine > 1e-6f ? new Vector3(turn.X, turn.Y, turn.Z) / sine * (angle / seconds) : Vector3.Zero;
        return (linear, angular);
    }

    private static Aabb Bounds(FluidColliderShape shape, Vector3 center, Quaternion rotation, Vector3 size)
    {
        var half = shape switch
        {
            FluidColliderShape.Box => size,
            FluidColliderShape.Sphere => new Vector3(size.X),
            _ => new Vector3(size.X, size.X + size.Y, size.X),
        };
        return new Aabb(-half, half).Transform(Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(center));
    }

    private void AddFluidCollider(in FluidCollider collider)
    {
        if (_fluidColliderCount == _fluidColliders.Length) Array.Resize(ref _fluidColliders, _fluidColliders.Length * 2);
        _fluidColliders[_fluidColliderCount++] = collider;
    }
}
