using System.Numerics;

namespace Vultured;

public sealed partial class AppServices
{
    private readonly List<(Node Node, Animator Animator)> _advancing = [];

    /// <summary>
    /// Advances every animator, walks the characters their root motion drives, then hands the events to the behaviours on
    /// each Animator's node. The events come last, when a script is free to replace animators.
    /// </summary>
    internal void AdvanceAnimators(float seconds, ScriptSession scripts)
    {
        _advancing.Clear();
        foreach (var (node, animator) in Animators) _advancing.Add((node, animator));
        foreach (var (node, animator) in _advancing)
        {
            animator.Advance(seconds);
            if (animator.RootMotionMode == RootMotionMode.Character) WalkCharacter(node, animator.RootMotion, seconds);
        }
        foreach (var (node, animator) in _advancing)
        {
            if (animator.RaisedEvents.Count == 0) continue;
            foreach (var script in scripts.On(node).ToArray())
                for (var index = 0; index < animator.RaisedEvents.Count && !script.Context.Ending; index++)
                {
                    using var _ = ScriptContext.Enter(script.Context);
                    script.OnAnimationEvent(animator.RaisedEvents[index]);
                }
        }
    }

    /// <summary>Finds the ground for feet: physics and terrain, from whoever runs the scene.</summary>
    internal GroundProbe? Ground { get; init; }

    /// <summary>
    /// Applies the constraints of every animator, once physics, tweens and the characters have moved the nodes they follow
    /// and before the scripts' LateUpdate, which so reads the final pose.
    /// </summary>
    internal void SolveConstraints(float seconds)
    {
        foreach (var (node, animator) in Animators)
        {
            if (animator.Constraints.Count == 0) continue;
            animator.Ground = CharacterAbove(node)?.Character is { IsGrounded: false } ? null : Ground;
            animator.SolveConstraints(seconds);
        }
    }

    private (Node Node, Physics.CharacterController Character)? CharacterAbove(Node node)
    {
        for (var owner = node; owner is not null; owner = owner.Parent)
            if (owner.Components?.Character is not null)
                return GetCharacter(owner) is { IsDestroyed: false } character ? (owner, character) : null;
        return null;
    }

    private void WalkCharacter(Node node, RootMotionDelta motion, float seconds)
    {
        if (!(seconds > 0) || CharacterAbove(node) is not var (owner, character)) return;
        character.Move(Vector3.TransformNormal(motion.Translation, node.WorldMatrix) / seconds, seconds);
        owner.Transform.Rotation = Quaternion.Normalize(owner.Transform.Rotation * motion.Rotation);
    }
}
