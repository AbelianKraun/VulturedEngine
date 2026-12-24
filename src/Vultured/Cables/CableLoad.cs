using System.Numerics;

namespace Vultured;

/// <summary>A rigid body a cable can hang from or pull, in the 3D or the 2D world.</summary>
internal interface ICableBody
{
    /// <summary>The body left its world.</summary>
    bool IsGone { get; }
    /// <summary>Forces move it: it is dynamic and not kinematic.</summary>
    bool IsPulled { get; }
    bool IsSleeping { get; }
    Vector3 CenterOfMass { get; }
    Vector3 LinearVelocity { get; }
    Vector3 AngularVelocity { get; }
    /// <summary>The velocity the next step of <paramref name="seconds"/> adds by itself: gravity, force zones and water.</summary>
    (Vector3 Linear, Vector3 Angular) Drift(float seconds);
    /// <summary>The change of the velocities that an impulse at the centre of mass and an angular impulse give.</summary>
    (Vector3 Linear, Vector3 Angular) VelocityChange(Vector3 impulse, Vector3 angularImpulse);
    /// <summary>Applies an impulse and an angular impulse before the step. The body may still fall asleep under it.</summary>
    void Pull(Vector3 impulse, Vector3 angularImpulse);
    void WakeUp();
    /// <summary>Where the body has a point of its node now. The node shows the body between two steps.</summary>
    Vector3 Follow(Node node, Vector3 point);

    /// <summary>Takes the weight of a cable that lies on the body. A light one does not wake it.</summary>
    void Lean(Vector3 impulse, Vector3 angularImpulse)
    {
        if (IsGone || !IsPulled || impulse == Vector3.Zero || !float.IsFinite(impulse.LengthSquared() + angularImpulse.LengthSquared())) return;
        if (IsSleeping)
        {
            // A quarter of its own weight, more or less, over a step.
            if (VelocityChange(impulse, Vector3.Zero).Linear.Length() < 0.04f) return;
            WakeUp();
        }
        Pull(impulse, angularImpulse);
    }
}

/// <summary>
/// What the cables on one body do to it in a step. All of them work on this estimate of its motion, so that two ropes share a
/// weight, and the body gets the sum before its world steps.
/// </summary>
internal sealed class CableLoad(ICableBody body)
{
    // Impulses on a sleeping body that differ less than this from the ones it fell asleep with do not wake it.
    private const float WakingShare = 0.02f, WakingSpeed = 0.002f;

    private Vector3 _linear, _angular, _driftLinear, _driftAngular;
    private Vector3 _inertiaX, _inertiaY, _inertiaZ;
    private float _inverseMass;
    private Vector3 _impulse, _angularImpulse, _lastImpulse, _lastAngularImpulse;

    public ICableBody Body => body;
    public long Stamp { get; set; }
    /// <summary>Ends and pins on the body in this step.</summary>
    public int Holds { get; set; }

    public void Begin(float seconds)
    {
        (_linear, _angular) = (body.LinearVelocity, body.AngularVelocity);
        (_driftLinear, _driftAngular) = body.Drift(seconds);
        _inverseMass = body.VelocityChange(Vector3.UnitX, Vector3.Zero).Linear.X;
        _inertiaX = body.VelocityChange(Vector3.Zero, Vector3.UnitX).Angular;
        _inertiaY = body.VelocityChange(Vector3.Zero, Vector3.UnitY).Angular;
        _inertiaZ = body.VelocityChange(Vector3.Zero, Vector3.UnitZ).Angular;
        _impulse = _angularImpulse = Vector3.Zero;
    }

    public void Integrate(float share)
    {
        _linear += _driftLinear * share;
        _angular += _driftAngular * share;
    }

    private Vector3 Turn(Vector3 angularImpulse) => _inertiaX * angularImpulse.X + _inertiaY * angularImpulse.Y + _inertiaZ * angularImpulse.Z;

    /// <param name="arm">From the centre of mass to the point.</param>
    public Vector3 VelocityAt(Vector3 arm) => _linear + Vector3.Cross(_angular, arm);

    /// <summary>The change of the velocity of a point that an impulse there gives.</summary>
    public Vector3 Give(Vector3 arm, Vector3 impulse) => impulse * _inverseMass + Vector3.Cross(Turn(Vector3.Cross(arm, impulse)), arm);

    public void Apply(Vector3 arm, Vector3 impulse)
    {
        var angular = Vector3.Cross(arm, impulse);
        _linear += impulse * _inverseMass;
        _angular += Turn(angular);
        _impulse += impulse;
        _angularImpulse += angular;
    }

    /// <summary>Hands the step's pull to the body.</summary>
    public void End()
    {
        if (body.IsGone || !float.IsFinite(_impulse.LengthSquared() + _angularImpulse.LengthSquared())) return;
        if (body.IsSleeping)
        {
            // Asleep it feels no gravity either, so it hangs still as long as the pull stays the same.
            var change = (_impulse - _lastImpulse).Length() * _inverseMass;
            var turn = Turn(_angularImpulse - _lastAngularImpulse).Length();
            if (change <= WakingSpeed + WakingShare * _impulse.Length() * _inverseMass
                && turn <= 4 * WakingSpeed + WakingShare * Turn(_angularImpulse).Length()) return;
            body.WakeUp();
        }
        (_lastImpulse, _lastAngularImpulse) = (_impulse, _angularImpulse);
        if (_impulse != Vector3.Zero || _angularImpulse != Vector3.Zero) body.Pull(_impulse, _angularImpulse);
    }
}
