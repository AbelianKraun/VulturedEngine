using System.Numerics;
using Vultured.Animation;
using Vultured.Physics;
using Vultured.Physics2D;
using Vultured.Splines;

namespace Vultured;

/// <summary>What of a frame goes back into the scene.</summary>
[Flags]
internal enum StateParts
{
    /// <summary>Transforms, visibility, animators and sprites.</summary>
    Look = 1,
    /// <summary>Where the bodies of the nodes are.</summary>
    Bodies = 2,
    /// <summary>Velocities, sleep, and what drives the nodes from here on.</summary>
    Motion = 4,
    Scripts = 8,
    Clock = 16,
    Shown = Look | Bodies | Scripts,
    All = Shown | Motion | Clock,
}

/// <summary>One node of the running scene with everything about it that a frame holds.</summary>
internal sealed class StateSubject
{
    [Flags]
    private enum Flags { Visible = 1 }

    private readonly AppServices _app;
    private readonly CharacterController? _character;
    private readonly PhysicsBody2D? _body2D;
    private readonly CharacterController2D? _character2D;
    private readonly Animator? _animator;
    private readonly SpriteAnimator? _sprites;
    private readonly SplineFollower? _follower;
    private readonly ITween[] _tweens;
    private readonly NavAgent? _agent;
    private readonly Breakable? _breakable;
    private readonly CharacterRagdoll? _fallen;
    private readonly Behaviour[] _scripts;
    /// <summary>The animator that moves this node as one of its bones.</summary>
    private readonly Animator? _poser;
#if VULTURED_BROWSER
    /// <summary>What moves the node when it is debris, which has no body here.</summary>
    private readonly IFragmentBody? _debris;
#else
    private readonly PhysicsBody? _body;
    private readonly Vehicle? _vehicle;
    private readonly Ragdoll? _ragdoll;
#endif

    public StateSubject(AppServices app, Node node, StateSubject? parent)
    {
        (_app, Node, Parent) = (app, node, parent);
        var components = node.Components;
        if (components is not null)
        {
            if (components.Character is not null) _character = app.GetCharacter(node);
            _body2D = app.GetBody2D(node);
            _character2D = app.GetCharacter2D(node);
            _sprites = components.SpriteAnimator is null ? null : app.GetSpriteAnimator(node);
            _follower = components.Follower is null ? null : app.FollowerOf?.Invoke(node);
            _breakable = components.Breakable is null ? null : node.Runtime.Breakable;
            _fallen = components.CharacterRagdoll is null ? null : node.Runtime.CharacterRagdoll;
        }
        // A script may give any node an animator.
        _animator = app.Animators.GetValueOrDefault(node);
        _tweens = app.TweensOf?.Invoke(node) ?? [];
        _agent = app.Navigation.GetAgent(node);
        _scripts = app.RecordableScripts(node);
        // The model's own node is moved by the game, not by the pose.
        for (var above = parent; above is not null && _poser is null; above = above.Parent)
            if (above._animator is { } animator && animator.Model.IsBone(node)) _poser = animator;
#if VULTURED_BROWSER
        _debris = app.Recorders.Scene.Breakables.Debris.FirstOrDefault(debris => debris.Node == node)?.Body;
#else
        _body = app.GetBody(node);
        _vehicle = components?.Vehicle is null ? null : app.GetVehicle(node);
        _ragdoll = app.GetRagdoll(node);
        IsSimulated = _body is { IsDynamic: true } || _vehicle is not null;
#endif
        IsUnderBody = parent is not null && (parent.IsSimulated || parent.IsUnderBody);
    }

    public Node Node { get; }
    public StateSubject? Parent { get; }
    private bool IsSimulated { get; }
    private bool IsUnderBody { get; }

#if !VULTURED_BROWSER
    private PhysicsBody? Moving => (_body ?? _vehicle?.Body) is { IsDestroyed: false, IsDynamic: true } body ? body : null;
#endif

    // ---- Reading the scene ----------------------------------------------------------------------------------------

    /// <summary>Adds this node's state after a fixed step. A body is where the step left it, which its node shows a little later.</summary>
    public void Write(RecordWriter state, List<StateSlot> slots, int index)
    {
        var start = state.Count;
        // The root of the scene stands still, and is recorded for its scripts only.
        if (Node.Parent is null)
        {
            WriteScripts();
            return;
        }
        // The state of the animator says where its bones are.
        if (_poser is null || !_poser.Moves(Node))
        {
            var (position, rotation) = Pose();
            state.Write(position);
            state.Write(rotation);
            state.Write(Node.Transform.Scale);
            state.Write((int)(Node.ShownByAuthor ? Flags.Visible : 0));
            Close(StateKind.Transform);
        }
#if VULTURED_BROWSER
        if (_debris is not null)
        {
            state.Write(_debris.Linear);
            state.Write(_debris.Angular);
            state.Write(0);
            Close(StateKind.Body);
        }
#else
        if (Moving is { } body)
        {
            var free = !body.IsKinematic;
            state.Write(free ? body.LinearVelocity : Vector3.Zero);
            state.Write(free ? body.AngularVelocity : Vector3.Zero);
            state.Write((body.IsSleeping ? 1 : 0) | (free ? 0 : 2));
            Close(StateKind.Body);
        }
        if (_vehicle is { Body.IsDestroyed: false })
        {
            _vehicle.Write(state);
            Close(StateKind.Vehicle);
        }
        if (_ragdoll is { IsDisposed: false })
        {
            _ragdoll.Write(state);
            Close(StateKind.Ragdoll);
        }
#endif
        if (_character is { IsDestroyed: false })
        {
            var (horizontal, vertical, grounded) = _character.Motion;
            state.Write(horizontal);
            state.Write(vertical);
            state.Write(grounded);
            Close(StateKind.Character);
        }
        if (_body2D is { IsDestroyed: false, Motion: not BodyMotion.Static })
        {
            state.Write(_body2D.Pose.P);
            state.Write(_body2D.Pose.Q.C);
            state.Write(_body2D.Pose.Q.S);
            state.Write(_body2D.LinearVelocity);
            state.Write(_body2D.AngularVelocity);
            state.Write(_body2D.IsAwake);
            Close(StateKind.Body2D);
        }
        if (_character2D is { Body.IsDestroyed: false })
        {
            state.Write(_character2D.Position);
            state.Write(_character2D.Velocity);
            Close(StateKind.Character2D);
        }
        if (_animator is not null)
        {
            _animator.Write(state);
            Close(StateKind.Animator);
        }
        if (_fallen is not null)
        {
            _fallen.Write(state);
            Close(StateKind.CharacterRagdoll);
        }
        if (_sprites is not null)
        {
            _sprites.Write(state);
            Close(StateKind.SpriteAnimator);
        }
        if (_follower is not null)
        {
            state.Write(_follower.Distance);
            state.Write(_follower.Direction);
            state.Write(_follower.Finished);
            Close(StateKind.Follower);
        }
        if (_tweens.Length > 0)
        {
            foreach (var tween in _tweens) state.Write((tween as ISeekableTween)?.Elapsed ?? 0);
            Close(StateKind.Tween);
        }
        if (_agent is not null)
        {
            state.Write(_agent.Destination.HasValue);
            state.Write(_agent.Destination ?? default);
            state.Write(_agent.Speed);
            Close(StateKind.Agent);
        }
        if (_breakable is not null)
        {
            // How many are left comes first; -1 is a whole one.
            var left = _breakable.IsBroken ? _breakable.Attached : null;
            state.Write(left?.Count ?? -1);
            for (var piece = 0; piece < left?.Count; piece++) state.Write(left[piece]);
            Close(StateKind.Breakable);
        }
        WriteScripts();

        void WriteScripts()
        {
            foreach (var script in _scripts)
            {
                if (script.Context.Ending) continue;
                using (ScriptContext.Enter(script.Context)) ((IRecordable)script).Record(state);
                Close(StateKind.Script, script);
            }
        }

        void Close(StateKind kind, Behaviour? script = null)
        {
            slots.Add(new(kind, index, start, state.Count - start, script));
            start = state.Count;
        }
    }

    /// <summary>The local pose of the node after the step.</summary>
    private (Vector3 Position, Quaternion Rotation) Pose()
    {
        var own = Node.OwnPose;
        if (_character is { IsDestroyed: false }) return (ToLocal(_character.FootPosition), own.Rotation);
        if (_body2D is { IsDestroyed: false, Motion: BodyMotion.Dynamic } && _app.Scene2D.NodePose(Node) is { } flat) return flat;
        if (_character2D is { Body.IsDestroyed: false })
            return (ToLocal(new(_character2D.Position, Node.WorldMatrix.M43)), own.Rotation);
#if !VULTURED_BROWSER
        if (Moving is { IsKinematic: false } body)
        {
            var above = ParentWorld();
            if (above.IsIdentity) return (body.Position, body.Rotation);
            if (Matrix4x4.Invert(above, out var inverse) && Matrix4x4.Decompose(above, out _, out var turned, out _))
                return (Vector3.Transform(body.Position, inverse), Quaternion.Normalize(Quaternion.Inverse(turned) * body.Rotation));
        }
#endif
        return own;
    }

    private Vector3 ToLocal(Vector3 world)
    {
        var above = ParentWorld();
        return !above.IsIdentity && Matrix4x4.Invert(above, out var inverse) ? Vector3.Transform(world, inverse) : world;
    }

    /// <summary>Where the parent is after the step: nodes above that a body moves still show an earlier pose.</summary>
    private Matrix4x4 ParentWorld() => !IsUnderBody ? Node.Parent?.WorldMatrix ?? Matrix4x4.Identity : Parent!.World();

    private Matrix4x4 World()
    {
        if (!IsSimulated && !IsUnderBody) return Node.WorldMatrix;
        var (position, rotation) = Pose();
        return Matrix4x4.CreateScale(Node.Transform.Scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position) * ParentWorld();
    }

    // ---- Writing the scene ----------------------------------------------------------------------------------------

    /// <summary>Shows a slot of a frame. <paramref name="next"/> is the frame after it, to stand <paramref name="blend"/> of the way to it.</summary>
    public void Show(StateSlot slot, int[] words, int[]? next, float blend, RecordNames names, StateParts parts)
    {
        var state = new RecordReader(words, slot.Offset, slot.Length, names);
        var after = next is null || blend <= 0 ? null : new RecordReader(next, slot.Offset, slot.Length, names);
        switch (slot.Kind)
        {
            case StateKind.Transform:
                var transform = Node.Transform;
                var (position, rotation, scale, flags) = Transform(state);
                if (after is not null)
                {
                    var (toPosition, toRotation, toScale, _) = Transform(after);
                    (position, rotation, scale) = (Vector3.Lerp(position, toPosition, blend), Quaternion.Slerp(rotation, toRotation, blend), Vector3.Lerp(scale, toScale, blend));
                }
                (transform.Position, transform.Rotation, transform.Scale) = (position, rotation, scale);
                Node.Visible = (flags & Flags.Visible) != 0;
                if ((parts & StateParts.Bodies) != 0) PlaceBody();
                break;
#if !VULTURED_BROWSER
            case StateKind.Vehicle when _vehicle is { Body.IsDestroyed: false } && (parts & StateParts.Bodies) != 0 && Fits(slot):
                _vehicle.Read(state);
                break;
            case StateKind.Ragdoll when _ragdoll is { IsDisposed: false } && (parts & StateParts.Bodies) != 0 && Fits(slot):
                _ragdoll.Show(state, after, blend);
                break;
#endif
            case StateKind.Body2D when _body2D is { IsDestroyed: false } && (parts & StateParts.Bodies) != 0:
                _app.Scene2D.Place(Node, new(state.ReadVector2(), new(state.ReadFloat(), state.ReadFloat())));
                break;
            case StateKind.Character2D when _character2D is { Body.IsDestroyed: false } && (parts & StateParts.Bodies) != 0:
                _app.Scene2D.Place(Node, new(state.ReadVector2(), Rot2.Identity));
                break;
            case StateKind.Animator:
                _animator?.Read(state, after, blend, runs: (parts & StateParts.Bodies) != 0);
                break;
            case StateKind.CharacterRagdoll when (parts & StateParts.Bodies) != 0:
                _fallen?.Show(state, after, blend);
                break;
            case StateKind.SpriteAnimator:
                _sprites?.Read(state);
                break;
            case StateKind.Breakable when _breakable is { IsBroken: true } && (parts & StateParts.Bodies) != 0:
                _breakable.ShowsPieces = state.ReadInt() >= 0;
                break;
            case StateKind.Script when (parts & StateParts.Scripts) != 0 && slot.Script is { Context.Ending: false } script:
                using (ScriptContext.Enter(script.Context)) ((IRecordable)script).Restore(state);
                break;
        }
    }

    /// <summary>Lets the game go on from a slot that <see cref="Show"/> put in place. All bodies stand where they should by now.</summary>
    public void Continue(StateSlot slot, int[] words, RecordNames names)
    {
        var state = new RecordReader(words, slot.Offset, slot.Length, names);
        switch (slot.Kind)
        {
#if VULTURED_BROWSER
            case StateKind.Body:
                _debris?.SetMotion(state.ReadVector3(), state.ReadVector3());
                break;
#else
            case StateKind.Body when Moving is { } body:
                var (linear, angular, flags) = (state.ReadVector3(), state.ReadVector3(), state.ReadInt());
                if (_vehicle is null) body.IsKinematic = (flags & 2) != 0;
                if (body.IsKinematic) break;
                (body.LinearVelocity, body.AngularVelocity) = (linear, angular);
                if ((flags & 1) != 0) body.Sleep();
                else body.WakeUp();
                break;
            case StateKind.Ragdoll when _ragdoll is { IsDisposed: false } && Fits(slot):
                _ragdoll.Continue(state, _app.Time.Total);
                break;
#endif
            case StateKind.Character when _character is { IsDestroyed: false }:
                _character.Motion = (state.ReadVector3(), state.ReadFloat(), state.ReadBool());
                break;
            case StateKind.Body2D when _body2D is { IsDestroyed: false, Motion: not BodyMotion.Static }:
                _ = state.ReadVector4();
                if (_body2D is { Motion: BodyMotion.Kinematic, FollowsNode: true }) break;
                (_body2D.LinearVelocity, _body2D.AngularVelocity) = (state.ReadVector2(), state.ReadFloat());
                if (!state.ReadBool() && _body2D.Motion == BodyMotion.Dynamic) _body2D.Sleep();
                break;
            case StateKind.Character2D when _character2D is { Body.IsDestroyed: false }:
                _ = state.ReadVector2();
                _character2D.Velocity = state.ReadVector2();
                break;
            case StateKind.CharacterRagdoll:
                _fallen?.Continue(state);
                break;
            case StateKind.Follower:
                _follower?.Return(state.ReadFloat(), state.ReadInt(), state.ReadBool());
                break;
            case StateKind.Tween:
                for (var index = 0; index < Math.Min(_tweens.Length, slot.Length); index++)
                {
                    if (_tweens[index] is not ISeekableTween tween) continue;
                    tween.Return(state.ReadFloat());
                    if (!tween.IsFinished && !_app.Tweens.Runs(tween)) _app.Tweens.Run(tween);
                }
                break;
            case StateKind.Agent:
                var going = state.ReadBool();
                var destination = state.ReadVector3();
                if (_agent is null) break;
                // Letting go first makes it look for a new path from where it is by now.
                _agent.Destination = null;
                (_agent.Destination, _agent.Speed) = (going ? destination : null, state.ReadFloat());
                break;
            case StateKind.Breakable when _breakable is { IsBroken: true, Scene: { } breakables }:
                var count = state.ReadInt();
                if (count == _breakable.Attached.Count) break;
                var left = count < 0 ? [.. Enumerable.Range(0, _breakable.PieceCount)] : new int[count];
                for (var piece = 0; piece < count; piece++) left[piece] = state.ReadInt();
                breakables.Rejoin(_breakable, left);
                break;
        }
    }

    /// <summary>
    /// Takes a body that the simulation moves from it, for as long as a recording moves it. Returns what gives it back, or
    /// null when there is no such body.
    /// </summary>
    public Action? Pin()
    {
#if !VULTURED_BROWSER
        if (Moving is { IsKinematic: false } body)
        {
            body.IsKinematic = true;
            return () =>
            {
                if (!body.IsDestroyed) body.IsKinematic = false;
            };
        }
#endif
        return null;
    }

#if !VULTURED_BROWSER
    private int _size;

    /// <summary>Whether a slot has as many words as the vehicle or ragdoll here writes: another backend or limb is not the one that was recorded.</summary>
    private bool Fits(StateSlot slot)
    {
        if (_size == 0)
        {
            var state = new RecordWriter(new());
            if (slot.Kind == StateKind.Vehicle) _vehicle!.Write(state);
            else _ragdoll!.Write(state);
            _size = state.Count;
        }
        return _size == slot.Length;
    }
#endif

    private static (Vector3, Quaternion, Vector3, Flags) Transform(RecordReader state) =>
        (state.ReadVector3(), state.ReadQuaternion(), state.ReadVector3(), (Flags)state.ReadInt());

    /// <summary>Puts the body of the node where the node is now.</summary>
    private void PlaceBody()
    {
        if (_character is { IsDestroyed: false }) _character.FootPosition = Node.WorldMatrix.Translation;
#if !VULTURED_BROWSER
        if (Moving is not { } body) return;
        if (Node.Parent is null || Node.Parent.WorldMatrix.IsIdentity) body.SetPose(Node.Transform.Position, Node.Transform.Rotation);
        else if (Matrix4x4.Decompose(Node.WorldMatrix, out _, out var rotation, out var position)) body.SetPose(position, rotation);
#endif
    }
}
