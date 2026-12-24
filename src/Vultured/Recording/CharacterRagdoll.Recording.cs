using System.Numerics;

namespace Vultured;

public sealed partial class CharacterRagdoll
{
    /// <summary>
    /// How it stands after a step: every limb with its speed while the character lies, and the way back up while it rises. A
    /// flinch is not kept, so going back to one shows the animation alone.
    /// </summary>
    internal void Write(RecordWriter state)
    {
        var kept = _bodies is null || State == RagdollState.Reacting ? RagdollState.Animated : State;
        state.Write((int)kept);
        if (kept == RagdollState.Animated) return;
        state.Write(_limbs.Length);
        if (kept == RagdollState.Ragdoll)
        {
            state.Write(_still);
            for (var limb = 0; limb < _limbs.Length; limb++)
            {
                var body = _bodies!.Body(limb);
                state.Write(body.Position);
                state.Write(Quaternion.Normalize(body.Rotation));
            }
            for (var limb = 0; limb < _limbs.Length; limb++)
            {
                var (linear, angular) = _bodies!.IsFree(limb) ? _bodies.Velocity(limb) : default;
                state.Write(linear);
                state.Write(angular);
            }
            return;
        }
        state.Write(_rising);
        state.Write(_riseTime);
        state.Write(_lyingRoot.Position);
        state.Write(_lyingRoot.Rotation);
        foreach (var turn in _lying) state.Write(turn);
        var (clip, space, loop, playing) = _resume ?? default;
        state.Write(_resume is not null);
        state.Write(clip);
        state.Write(space?.Settings.Name);
        state.Write(loop);
        state.Write(playing);
    }

    /// <summary>
    /// Takes the character to a recorded moment, with every body held there. <see cref="StateChanged"/> is not raised: a script
    /// that keeps the state for itself records it.
    /// </summary>
    internal void Show(RecordReader state, RecordReader? next, float blend)
    {
        var kept = (RagdollState)state.ReadInt();
        next?.ReadInt();
        if (kept == RagdollState.Animated && State == RagdollState.Animated) return;
        var count = kept == RagdollState.Animated ? 0 : state.ReadInt();
        next?.ReadInt();
        // A character whose ragdoll changed since, or whose player has none, keeps to its clips.
        if (kept == RagdollState.Animated || !Prepare() || count != _limbs.Length) kept = RagdollState.Animated;
        _started = true;
        State = kept;
        for (var limb = 0; _bodies is not null && limb < _limbs.Length; limb++) _bodies.Hold(limb);
        if (_bodies is not null)
        {
            _bodies.Solid = kept == RagdollState.Ragdoll;
            _bodies.CapsuleAway = kept == RagdollState.Ragdoll;
        }
        Array.Clear(_left);
        Array.Clear(_linear);
        Array.Clear(_angular);
        (_tracked, _resume) = (false, null);
        switch (kept)
        {
            case RagdollState.Animated:
                Array.Clear(_weight);
                break;
            case RagdollState.Ragdoll:
                Array.Fill(_weight, 1);
                _still = state.ReadFloat();
                next?.ReadFloat();
                for (var limb = 0; limb < count; limb++)
                {
                    var (position, rotation) = state.ReadPose();
                    if (next?.ReadPose() is var (toPosition, toRotation))
                        (position, rotation) = (Vector3.Lerp(position, toPosition, blend), Quaternion.Slerp(rotation, toRotation, blend));
                    _bodies!.Place(limb, new(position, rotation));
                }
                break;
            case RagdollState.GettingUp:
                (_rising, _riseTime) = (state.ReadFloat(), state.ReadFloat());
                if (next is not null) _rising = float.Lerp(_rising, next.ReadFloat(), blend);
                var (at, turned) = state.ReadPose();
                _lyingRoot = new(at, turned);
                for (var limb = 0; limb < count; limb++) _lying[limb] = state.ReadQuaternion();
                var (resumes, clip, space, loop, playing) = (state.ReadBool(), state.ReadInt(), state.ReadString(), state.ReadBool(), state.ReadBool());
                if (resumes) _resume = (clip, _animator!.BlendSpaces.FirstOrDefault(known => known.Settings.Name == space), loop, playing);
                Array.Fill(_weight, 1 - Smooth(_rising / _riseTime));
                ReadClip();
                _clip.CopyTo(_shown, 0);
                break;
        }
    }

    /// <summary>Lets the character fall on from limbs that <see cref="Show"/> put in place.</summary>
    internal void Continue(RecordReader state)
    {
        if (State != RagdollState.Ragdoll || (RagdollState)state.ReadInt() != RagdollState.Ragdoll) return;
        state.ReadInt();
        state.ReadFloat();
        for (var limb = 0; limb < _limbs.Length; limb++) state.ReadPose();
        for (var limb = 0; limb < _limbs.Length; limb++)
        {
            _bodies!.Free(limb, state.ReadVector3(), state.ReadVector3());
            _bodies.Drive(limb, 0, Settings.JointFriction);
        }
    }
}
