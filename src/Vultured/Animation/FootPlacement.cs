using System.Numerics;

namespace Vultured;

/// <summary>
/// Stands the feet on the ground under them: physics colliders and, on desktop, the terrain. The clips are taken to walk
/// on a flat floor at the height of the Animator's node. Each foot keeps its height over that floor and gets the ground's
/// instead, the hips go down until the lower foot reaches, and the soles tilt with the slope. While a character
/// controller on the node or above it is in the air, the pose is left to the animation.
/// </summary>
public sealed class FootPlacement : AnimatorConstraint
{
    private struct Foot
    {
        public int Upper, Middle, End;
        public float Rest;
        public float Offset;
        public Vector3 Normal;
        // This frame's animated pose and ground, kept while the hips move.
        public Vector3 Position;
        public Quaternion Rotation;
        public bool Hit;
        public float Ground;
        public Vector3 Slope;
    }

    /// <summary>Where a foot is and how high its sole is above the floor of the animation, both in the world.</summary>
    internal readonly record struct Contact(Vector3 Position, float Lift, bool OnGround);

    private readonly string[] _names;
    private Contact[] _contacts = [];
    private Foot[] _feet = [];
    private int _pelvis;
    private float _hips;
    private float _floor;
    private bool _started;

    /// <param name="name">Name to find the constraint by.</param>
    /// <param name="feet">The foot bones, at the ankles. The two bones above each one bend.</param>
    /// <param name="pelvis">The bone that lowers the body; null is the topmost joint of the skin.</param>
    public FootPlacement(string name, IEnumerable<string> feet, string? pelvis = null) : base(name)
    {
        _names = [.. feet];
        if (_names.Length == 0) throw new ArgumentException("Name at least one foot.", nameof(feet));
        Pelvis = pelvis;
    }

    public IReadOnlyList<string> Feet => _names;
    public string? Pelvis { get; }

    /// <summary>How far above or below the node the ground may be, in metres. Ground further away is not stood on.</summary>
    public float StepHeight { get; set => field = NotNegative(value, nameof(StepHeight)); } = 0.4f;

    /// <summary>Metres from the sole up to the foot bone. 0 takes the height of the bone in the rest pose.</summary>
    public float FootHeight { get; set => field = NotNegative(value, nameof(FootHeight)); }

    /// <summary>The steepest slope the soles follow, in degrees. 0 keeps the feet as animated.</summary>
    public float MaxTilt
    {
        get;
        set => field = value is >= 0 and <= 90 ? value : throw new ArgumentOutOfRangeException(nameof(MaxTilt));
    } = 40;

    /// <summary>Which way the knees bend when the animation has the legs straight, in the model's space with the model at rest.</summary>
    public Vector3 Bend { get; set => field = Direction(value, nameof(Bend)); } = Vector3.UnitZ;

    /// <summary>Seconds the feet and hips take to cover about two thirds of the way to a new height. 0 moves them at once.</summary>
    public float Smoothing { get; set => field = NotNegative(value, nameof(Smoothing)); } = 0.08f;

    /// <summary>The collision layers to stand on, one bit per layer. Leave out the layer of what the character wears or holds.</summary>
    public uint LayerMask { get; set; } = Physics.PhysicsLayers.All;

    /// <summary>How far the hips are above the animation now, in metres: negative on uneven ground.</summary>
    public float PelvisOffset => _hips * Weight;

    /// <summary>The feet as the last frame left them.</summary>
    internal ReadOnlySpan<Contact> Contacts => _contacts;

    /// <summary>How many feet had ground under them in the last frame.</summary>
    public int FeetOnGround { get; private set; }

    private protected override void BindBones(AnimationRig rig)
    {
        if (rig.Flat) throw new ArgumentException("Foot placement stands on the ground of the 3D physics. Use two-bone IK for the legs of a sprite rig.");
        var pelvis = Pelvis is null ? rig.RootBone : Require(rig, Pelvis);
        if (pelvis < 0) throw new ArgumentException("The model has no skin, so name the pelvis bone.");
        var feet = new Foot[_names.Length];
        for (var index = 0; index < feet.Length; index++)
        {
            var (upper, middle, end) = TwoBoneIk.Limb(rig, _names[index]);
            feet[index] = new() { Upper = upper, Middle = middle, End = end, Rest = rig.RestPosition(end).Y, Normal = Vector3.UnitY };
        }
        (_pelvis, _feet, _contacts) = (pelvis, feet, new Contact[feet.Length]);
    }

    internal override void Solve(ConstrainedPose pose, float seconds)
    {
        FeetOnGround = 0;
        if (Weight == 0)
        {
            _started = false;
            return;
        }
        var floor = pose.ToWorld.Translation.Y;
        var scale = Vector3.TransformNormal(Vector3.UnitY, pose.ToWorld).Length();
        var lowest = float.PositiveInfinity;
        var index = 0;
        foreach (ref var foot in _feet.AsSpan())
        {
            foot.Position = Vector3.Transform(pose.Position(foot.End), pose.ToWorld);
            foot.Rotation = pose.Rotation(foot.End);
            var sole = floor + (FootHeight > 0 ? FootHeight : foot.Rest * scale);
            foot.Hit = pose.Ground is { } probe && probe(foot.Position with { Y = floor + StepHeight }, 2 * StepHeight, LayerMask, pose.Root,
                out var ground, out foot.Slope) && float.IsFinite(foot.Ground = ground.Y - floor);
            _contacts[index++] = new(foot.Position with { Y = foot.Hit ? floor + foot.Ground : floor }, foot.Position.Y - sole, foot.Hit);
            if (!foot.Hit) continue;
            FeetOnGround++;
            lowest = MathF.Min(lowest, foot.Ground);
        }

        // On the ground, feet and hips keep their height in the world while the node climbs a step under them.
        var climbed = _started ? floor - _floor : 0;
        var step = _started ? Approach(seconds, Smoothing) : 1;
        _hips = Follow(_hips, FeetOnGround > 0, FeetOnGround > 0 ? lowest : 0);
        (_floor, _started) = (floor, true);

        var up = Vector3.UnitY;
        pose.Shift(_pelvis, Vector3.TransformNormal(up * (_hips * Weight), pose.FromWorld));
        foreach (ref var foot in _feet.AsSpan())
        {
            foot.Offset = Follow(foot.Offset, foot.Hit, foot.Hit ? foot.Ground : 0);
            foot.Normal = Vector3.Normalize(Vector3.Lerp(foot.Normal, foot.Hit ? Held(foot.Slope) : up, step));
            var height = FootHeight > 0 ? FootHeight : foot.Rest * scale;
            var goal = foot.Position + up * foot.Offset + (foot.Normal - up) * height;
            pose.Reach(foot.Upper, foot.Middle, foot.End, Vector3.Transform(Vector3.Lerp(foot.Position, goal, Weight), pose.FromWorld), Bend);

            var tilt = Quaternion.Slerp(Quaternion.Identity, ConstrainedPose.Between(up, foot.Normal), Weight);
            tilt = Quaternion.Inverse(pose.WorldRotation) * tilt * pose.WorldRotation;
            pose.Rotate(foot.End, tilt * foot.Rotation * Quaternion.Inverse(pose.Rotation(foot.End)));
        }

        float Follow(float offset, bool grounded, float wanted)
        {
            if (grounded) offset = Math.Clamp(offset - climbed, -StepHeight, StepHeight);
            return float.Lerp(offset, wanted, step);
        }

        Vector3 Held(Vector3 normal)
        {
            var angle = MathF.Acos(Math.Clamp(normal.Y, -1, 1));
            var limit = MaxTilt * MathF.PI / 180;
            return angle <= limit ? normal
                : Vector3.Transform(up, Quaternion.Slerp(Quaternion.Identity, ConstrainedPose.Between(up, normal), limit / angle));
        }
    }
}
