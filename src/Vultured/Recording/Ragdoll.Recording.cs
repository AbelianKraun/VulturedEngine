#if !VULTURED_BROWSER
using System.Numerics;

namespace Vultured.Physics;

public sealed partial class Ragdoll
{
    internal bool IsDisposed => _disposed;

    /// <summary>Seconds to add to the clock of the scene for the clip it follows, after time went back.</summary>
    internal double ClipShift { get; private set; }

    /// <summary>The mode, the clip's time and every limb after a step.</summary>
    internal void Write(RecordWriter state)
    {
        state.Write((int)Mode);
        state.Write(_time);
        state.Write(Mode == RagdollMode.Recovering ? _duration - _elapsed : 0);
        foreach (var link in _links)
        {
            state.Write(link.Body.Position);
            state.Write(link.Body.Rotation);
        }
        foreach (var link in _links)
        {
            var free = !link.Body.IsKinematic;
            state.Write(free ? link.Body.LinearVelocity : Vector3.Zero);
            state.Write(free ? link.Body.AngularVelocity : Vector3.Zero);
        }
    }

    /// <summary>Puts the limbs where a recording has them, in the skin too.</summary>
    internal void Show(RecordReader state, RecordReader? next, float blend)
    {
        ReadHead(state);
        if (next is not null) ReadHead(next);
        var worldToModel = RagdollMath.Inverse(_modelToWorld);
        foreach (var link in _links)
        {
            var (position, rotation) = (state.ReadVector3(), state.ReadQuaternion());
            link.Body.SetPose(position, rotation);
            if (next is not null)
                (position, rotation) = (Vector3.Lerp(position, next.ReadVector3(), blend), Quaternion.Slerp(rotation, next.ReadQuaternion(), blend));
            _overrides[link.JointIndex] = link.BoneFromBody * RagdollMath.Matrix(position, rotation) * worldToModel;
        }
        _skin.Sample(_clip, _time, _loop, _overrides);
    }

    /// <summary>Goes on from limbs that <see cref="Show"/> put in place.</summary>
    internal void Continue(RecordReader state, double now)
    {
        var (mode, time, left) = ReadHead(state);
        ClipShift = time - now;
        _time = time;
        for (var index = 0; index < _links.Length; index++) state.ReadPose();
        if (mode is RagdollMode.Ragdoll or RagdollMode.Recovering && Mode != RagdollMode.Ragdoll) EnterRagdoll();
        else if (mode == RagdollMode.Powered && Mode != RagdollMode.Powered) EnterPowered(_drive);
        else if (mode == RagdollMode.Animated)
        {
            foreach (var link in _links) link.Body.IsKinematic = true;
            Mode = RagdollMode.Animated;
        }
        // Letting go of the limbs moved them to the clip's pose, so they go back first.
        foreach (var link in _links)
            if (_overrides[link.JointIndex] is { } bone) SetBodyPose(link.Body, link.BodyFromBone * bone * _modelToWorld);
        foreach (var link in _links)
        {
            var (linear, angular) = (state.ReadVector3(), state.ReadVector3());
            if (link.Body.IsKinematic) continue;
            (link.Body.LinearVelocity, link.Body.AngularVelocity) = (linear, angular);
        }
        if (mode == RagdollMode.Recovering && left > 0) BeginRecovery(left);
    }

    private static (RagdollMode Mode, float Time, float Left) ReadHead(RecordReader state) =>
        ((RagdollMode)state.ReadInt(), state.ReadFloat(), state.ReadFloat());

    /// <summary>The bones of a recorded moment, in the world.</summary>
    internal Matrix4x4[] Bones(RecordReader state)
    {
        ReadHead(state);
        return [.. _links.Select(link =>
        {
            var (position, rotation) = state.ReadPose();
            return link.BoneFromBody * RagdollMath.Matrix(position, rotation);
        })];
    }
}
#endif
