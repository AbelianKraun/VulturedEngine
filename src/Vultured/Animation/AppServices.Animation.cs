using System.Numerics;

namespace Vultured;

public sealed partial class AppServices
{
    private readonly List<(Node Node, Animator Animator)> _advancing = [];
    private readonly List<(Node Node, SpriteAnimator Animator)> _flipping = [];
    private List<SpringBones> _springs = [], _lastSprings = [];
    private readonly List<Node> _sprung = [];
    private long _sprungAt = -1;
    private readonly List<MorphTargets> _blendingMorphs = [];

    /// <summary>
    /// The morph targets of the meshes on <paramref name="node"/> and below it, or null where none has any: their names and
    /// weights, and the expressions of the Morph targets component, which is not needed for the rest.
    /// </summary>
    public MorphTargets? GetMorphTargets(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!node.Runtime.MorphTargets.Any) return null;
        node.Runtime.MorphTargets.Running = _blendingMorphs;
        return node.Runtime.MorphTargets;
    }

    /// <summary>
    /// A state machine of the project (<c>.animator</c>), for <see cref="Animator.SetController(AnimatorController)"/>. The same
    /// key gives the same one. Change it with <c>with</c>: that makes a copy and leaves the others as they are.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is not an animator controller.</exception>
    public AnimatorController LoadAnimatorController(string key) => _scene.ResolveAnimatorController?.Invoke(key)
        ?? throw new FileNotFoundException($"There is no animator controller '{key}'.", key);

    /// <summary>
    /// The Sprite animator of <paramref name="node"/>, or null when it has none: its clips, the one that plays, the speed
    /// and the flips. Add one by assigning <see cref="NodeComponents.SpriteAnimator"/> beside a Sprite.
    /// </summary>
    public SpriteAnimator? GetSpriteAnimator(Node node) => node.Runtime.SpriteAnimator;

    /// <summary>
    /// Advances every animator and sprite animator, walks the characters their root motion drives, then hands the events to the behaviours on
    /// each one's node. The events come last, when a script is free to replace animators.
    /// </summary>
    internal void AdvanceAnimators(float seconds, ScriptSession scripts)
    {
        for (var index = _blendingMorphs.Count - 1; index >= 0; index--)
            if (!_blendingMorphs[index].Advance(seconds)) _blendingMorphs.RemoveAt(index);
        _advancing.Clear();
        foreach (var (node, animator) in Animators) _advancing.Add((node, animator));
        _scene.Animation.Plan(Animators, scripts.Running, seconds, Options.Graphics.Active);
        foreach (var (node, animator) in _advancing)
        {
            animator.AdvancePlanned(seconds);
            if (animator.RootMotionMode == RootMotionMode.Character) WalkCharacter(node, animator.RootMotion, seconds);
        }
        foreach (var (node, animator) in _advancing)
        {
            // A script finds the foot where the step sounds, also when nobody sees it.
            if ((animator.RaisedEvents.Count > 0 || animator.StateChanges.Count > 0) && animator.UpdateState == AnimatorUpdate.Culled && _scene.Animation.HasScript(node)) animator.Refresh(springs: false);
            Tell(node, animator.StateChanges);
            Raise(node, animator.RaisedEvents);
        }
        _flipping.Clear();
        CollectSpriteAnimators(_scene.Root);
        foreach (var (node, animator) in _flipping)
        {
            // The clips may come with the texture, which loads when the sprite is first drawn.
            node.Runtime.Sprite?.Refresh(_scene.ResolveSceneTexture);
            animator.Advance(seconds);
        }
        foreach (var (node, animator) in _flipping) Raise(node, animator.RaisedEvents);

        void Tell(Node node, IReadOnlyList<AnimatorStateChange> changes)
        {
            if (changes.Count == 0) return;
            foreach (var script in scripts.On(node).ToArray())
                for (var index = 0; index < changes.Count && !script.Context.Ending; index++)
                {
                    using var _ = ScriptContext.Enter(script.Context);
                    script.OnAnimationState(changes[index]);
                }
        }

        void Raise(Node node, IReadOnlyList<AnimationEvent> events)
        {
            if (events.Count == 0) return;
            for (var index = 0; index < events.Count; index++) Surfaces.OnAnimationEvent(node, events[index]);
            foreach (var script in scripts.On(node).ToArray())
                for (var index = 0; index < events.Count && !script.Context.Ending; index++)
                {
                    using var _ = ScriptContext.Enter(script.Context);
                    script.OnAnimationEvent(events[index]);
                }
        }
    }

    private void CollectSpriteAnimators(Node node)
    {
        if (node.Runtime.SpriteAnimator is { } animator) _flipping.Add((node, animator));
        foreach (var child in node.Children) CollectSpriteAnimators(child);
    }

    /// <summary>
    /// Takes the swing off the plain nodes of spring bones. The host calls it as a frame begins, so that saves, scripts, tweens
    /// and physics find the pose they gave the nodes.
    /// </summary>
    internal void RestoreSprings()
    {
        foreach (var springs in _springs) springs.Restore();
    }

    /// <summary>Finds the ground for feet: physics and terrain, from whoever runs the scene.</summary>
    internal GroundProbe? Ground { get; init; }

    /// <summary>
    /// The Spring bones component of <paramref name="node"/> at runtime, or null when it has none: its settings, the bones
    /// that swing and <see cref="SpringBones.Reset"/>. Add or remove the component through <see cref="Node.Components"/>.
    /// </summary>
    public SpringBones? GetSpringBones(Node node) => node.Runtime.SpringBones;

    /// <summary>
    /// Applies the constraints of every animator, once physics, tweens and the characters have moved the nodes they follow
    /// and before the scripts' LateUpdate, which so reads the final pose. The spring bones swing last, over that pose.
    /// </summary>
    internal void SolveConstraints(float seconds)
    {
        GatherSprings();
        foreach (var (node, animator) in Animators)
        {
            if (animator.Constraints.Count > 0) animator.Ground = CharacterAbove(node)?.Character is { IsGrounded: false } ? null : Ground;
            animator.Settle(seconds);
        }
        // Nodes without an Animator may hang from the bones of one.
        foreach (var springs in _springs)
            if (springs.OnNodes) springs.SolveNodes(seconds);
    }

    private void GatherSprings()
    {
        (_springs, _lastSprings) = (_lastSprings, _springs);
        _springs.Clear();
        if (_sprungAt != Node.Edits)
        {
            _sprungAt = Node.Edits;
            _sprung.Clear();
            Collect(_scene.Root);
        }
        foreach (var node in _sprung)
            if (node.VisibleInHierarchy && node.Runtime.SpringBones is { } springs && springs.Refresh()) _springs.Add(springs);
        // One that was removed or hidden leaves its bones as animated, and starts over when it comes back.
        foreach (var springs in _lastSprings)
            if (!_springs.Contains(springs)) springs.Release();
        foreach (var animator in Animators.Values) animator.Springs.Clear();
        foreach (var springs in _springs)
        {
            springs.Attach(Animators);
            springs.Blow(AirAt(springs.Node, springs.Settings.GlobalWind));
            springs.Host?.Springs.Add(springs);
        }

        void Collect(Node node)
        {
            if (node.Components?.SpringBones is not null) _sprung.Add(node);
            var children = node.Children;
            for (var index = 0; index < children.Count; index++) Collect(children[index]);
        }
    }

    /// <summary>The scene's wind where <paramref name="node"/> is, in m/s.</summary>
    private Vector3 AirAt(Node node, bool global) => _scene.Wind.At(node.WorldMatrix.Translation, node.LayerMask, global);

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
