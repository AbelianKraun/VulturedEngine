using System.Numerics;
using Vultured.Animation;
using Vultured.Physics;
using Vultured.Splines;
using Vultured.Ui;

namespace Vultured;

public sealed partial class SceneRuntime
{
    /// <summary>Game seconds until the next fixed step, for a host that stands still between two of them.</summary>
    internal float ToFixedStep => _physics is { } physics ? physics.FixedDeltaTime * (1 - physics.Alpha) : _fixedStep.StepSeconds * (1 - _fixedStep.Alpha);

    /// <summary>The behaviours running on <paramref name="node"/>, in the order they were attached.</summary>
    internal IEnumerable<Behaviour> ScriptsOn(Node node) => _scripts?.On(node) ?? [];

    /// <summary>
    /// Takes over what a tool changed on a node of the running scene. Most components read their settings as they run; this
    /// is for those that were made from them when the scene started. Values that changed are set on the running object
    /// where it can take them, and it is made again where it cannot.
    /// </summary>
    /// <param name="before">The node's components before the change.</param>
    /// <param name="moved">The node was given another place, so its body, vehicle and character go there with those below it.</param>
    internal void Refresh(Node node, NodeComponents? before, bool moved)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // First, for what is made again below starts where the node is.
        if (moved) Place(node);
        var after = node.Components;
        if (ReferenceEquals(before, after)) return;
        RefreshAgent(node, before?.NavAgent, after?.NavAgent);
        RefreshText(node, before?.WorldText, after?.WorldText);
        RefreshCamera(node, before?.Camera, after?.Camera);
        RefreshEffects(node, before, after);
        RefreshBody(node, before?.Body, after?.Body);
        RefreshCharacter(node, before?.Character, after?.Character);
        RefreshPath(node, before?.Path, after?.Path);
        if (before?.Tilemap is null && after?.Tilemap is not null) _tilemaps.Add(new(node));
        if (after?.Tilemap is null) _tilemaps.RemoveAll(item => Take(item.Node == node, item.Destroy));
        if (before?.Follower != after?.Follower) RefreshFollower(node, before?.Follower, after?.Follower);
        if (before?.Widget != after?.Widget) RefreshWidget(node, before?.Widget, after?.Widget);
        if (before?.Tween != after?.Tween) RefreshTween(node, after?.Tween);
        if (before?.Ragdoll != after?.Ragdoll) RefreshRagdoll(node, after?.Ragdoll);
        if (before?.Vehicle != after?.Vehicle) RefreshVehicle(node, after?.Vehicle);
        // Another rig has other bones and clips, so its animator starts again.
        var rigged = before?.SpriteRig?.Rig != after?.SpriteRig?.Rig || before?.SpriteRig is null != after?.SpriteRig is null;
        if (rigged) _scene.PrepareSpriteRig(node);
        if (rigged || before?.Animator != after?.Animator) RefreshAnimator(node, rigged ? null : before?.Animator, after?.Animator);
        if (before?.Cloth != after?.Cloth || before?.SoftBody != after?.SoftBody) RefreshDeformable(node);
        if (before?.Joint != after?.Joint) RefreshJoint(node, after?.Joint);
        RefreshVideo(node, before?.Video, after?.Video);
        if (before?.Breakable is null && after?.Breakable is not null) _scene.Breakables.Adopt(node);
        SyncTilemaps();
    }

    private static bool Take(bool mine, Action release)
    {
        if (mine) release();
        return mine;
    }

    /// <summary>Disposes some of what <see cref="OwnBy{T}"/> keeps for a node, the last made first.</summary>
    private void Release(Node node, params ReadOnlySpan<IDisposable?> made)
    {
        for (var index = made.Length - 1; index >= 0; index--)
        {
            if (made[index] is not { } resource) continue;
            if (_nodeResources.GetValueOrDefault(node) is { } owned) owned.Remove(resource);
            resource.Dispose();
        }
    }

    private void Place(Node node)
    {
        if (_bodies.FirstOrDefault(entry => entry.Node == node).Body is { IsDestroyed: false } body && node.Components?.Body is { } settings
            && !PhysicsAuthoring.Apply(body, node, settings, settings)) RebuildBody(node, settings);
        _services.RestoreMotion(node, moved: true, null);
        if (_pathBodies.RemoveAll(entry => Take(entry.Node == node, entry.Body.Destroy)) > 0) AddPathCollision(node);
        if (_deformables.TryGetValue(node, out var soft) && node.Components is { Cloth: not null } or { SoftBody: not null } && soft.Body.World is not null) RefreshDeformable(node);
        foreach (var child in node.Children) Place(child);
    }

    private void RefreshAgent(Node node, NavAgentSettings? before, NavAgentSettings? after)
    {
        if (before == after) return;
        if (after is null) _scene.Navigation.RemoveAgent(node);
        else if (before is null || _scene.Navigation.GetAgent(node) is not { } agent) AddNavAgent(node, after);
        else
        {
            if (before.Destination != after.Destination) agent.Destination = after.Destination;
            if (before.Speed != after.Speed) agent.Speed = after.Speed;
            if (before.TurnSpeed != after.TurnSpeed) agent.TurnSpeed = after.TurnSpeed;
        }
    }

    private void RefreshText(Node node, WorldTextSettings? before, WorldTextSettings? after)
    {
        if (before == after) return;
        if (before is not null && after is not null && _authoredTexts.Find(entry => entry.Node == node).Text is { } live)
        {
            LiveValues.Carry(ShownText(node, before), ShownText(node, after), live);
            return;
        }
        _authoredTexts.RemoveAll(entry => Take(entry.Node == node, () => _scene.WorldTexts.Remove(entry.Text)));
        if (after is null) return;
        var text = ShownText(node, after);
        _authoredTexts.Add((node, text));
        _scene.WorldTexts.Add(text);
    }

    private void RefreshCamera(Node node, CameraSettings? before, CameraSettings? after)
    {
        if (before == after) return;
        if (before is not null && after is not null && _cameraViews.TryGetValue(node, out var view) && !after.Main
            && (before.OutputWidth, before.OutputHeight, before.MonitorNode) == (after.OutputWidth, after.OutputHeight, after.MonitorNode))
        {
            var changed = after.CreateView();
            LiveValues.Carry(before.CreateView().Camera, changed.Camera, view.Camera);
            (view.Viewport, view.Order, view.LayerMask) = (changed.Viewport, changed.Order, changed.LayerMask);
            return;
        }
        if (_cameraViews.TryGetValue(node, out view))
        {
            var shown = _monitorMaterials.Values.FirstOrDefault(entry => entry.Camera == node).View;
            // Takes the monitor's picture down too.
            var target = view.Target;
            RemoveCameras([node]);
            Release(node, target, shown);
        }
        if (after is not { Main: false }) return;
        AddCamera(node, after);
        AddMainViewForOffscreenCameras();
        BindMonitor(node);
    }

    private void RefreshEffects(Node node, NodeComponents? before, NodeComponents? after)
    {
        var alone = new HashSet<Node> { node };
        if (before?.Particles != after?.Particles)
        {
            if (before?.Particles is { } was && after?.Particles is { } particles && _particles.Find(node) is { } emitter
                && (was.Capacity, was.Seed) == (particles.Capacity, particles.Seed))
            {
                LiveValues.Carry(AuthoredEmitters.Create(node, was), AuthoredEmitters.Create(node, particles), emitter);
                _particles.Aim(node, particles);
                if (was.Texture != particles.Texture) emitter.Texture = particles.Texture is { } key ? ResolveTexture(key, _assets) : null;
            }
            else
            {
                _particles.Remove(_scene, alone);
                if (after?.Particles is { } added) AddParticles(_scene, node, added, _assets);
            }
        }
        if (before?.Trail != after?.Trail)
        {
            Texture? Picture(TrailSettings settings) => settings.Texture is { } key ? ResolveTexture(key, _assets) : null;
            if (before?.Trail is { } was && after?.Trail is { } trail && _trails.Find(node) is { } live)
                LiveValues.Carry(AuthoredTrails.Create(was, Picture(was)), AuthoredTrails.Create(trail, Picture(trail)), live);
            else
            {
                _trails.Remove(_scene, alone);
                if (after?.Trail is { } added) _trails.Add(_scene, node, added, Picture(added));
            }
        }
        if (before?.Flame == after?.Flame) return;
        var index = _flames.FindIndex(entry => entry.Node == node);
        if (index >= 0 && before?.Flame is { } old && after?.Flame is { } flame)
        {
            LiveValues.Carry(CreateFlame(node, old), CreateFlame(node, flame), _flames[index].Flame);
            _flames[index] = _flames[index] with { Intensity = flame.Intensity, Light = flame.LightIntensity };
            return;
        }
        _flames.RemoveAll(entry => Take(entry.Node == node, () => _scene.Flames.Remove(entry.Flame)));
        if (after?.Flame is { } lit) AddFlame(_scene, node, lit);
    }

    private void RefreshBody(Node node, BodySettings? before, BodySettings? after)
    {
        if (before == after) return;
        var index = _bodies.FindIndex(entry => entry.Node == node);
        if (index >= 0 && before is not null && after is not null && !_bodies[index].Body.IsDestroyed
            && PhysicsAuthoring.Apply(_bodies[index].Body, node, before, after))
        {
            _bodies[index] = _bodies[index] with { Motion = after.Motion };
            return;
        }
        RebuildBody(node, after);
        // A path's own collider gives way to a body.
        RefreshPath(node, null, node.Components?.Path);
    }

    /// <summary>Makes the node's body again where the node is, with the speed of the old one and the joints that held it.</summary>
    private void RebuildBody(Node node, BodySettings? settings)
    {
        var held = new List<Node>();
        SavedMotion? motion = null;
        _bodies.RemoveAll(entry => Take(entry.Node == node, () =>
        {
            motion = _services.ReadMotion(node);
            held.AddRange(_joints.Where(item => !item.Joint.IsDestroyed && (item.Joint.BodyA == entry.Body || item.Joint.BodyB == entry.Body)).Select(item => item.Node));
            _splashes.Forget(entry.Body);
            _kinematicPoses.Remove(entry.Body);
            entry.Body.Destroy();
        }));
        _joints.RemoveAll(item => item.Joint.IsDestroyed);
        if (settings is null) return;
        AddBody(node, settings);
        _services.RestoreMotion(node, moved: false, motion);
        foreach (var holder in held)
            if (holder.Components?.Joint is { } joint) AddJoint(holder, joint);
    }

    private void RefreshJoint(Node node, JointSettings? after)
    {
        _joints.RemoveAll(item => item.Joint.IsDestroyed || Take(item.Node == node, item.Joint.Destroy));
        if (after is not null) AddJoint(node, after);
    }

    private void RefreshCharacter(Node node, CharacterSettings? before, CharacterSettings? after)
    {
        if (before == after) return;
        var index = _characters.FindIndex(entry => entry.Node == node);
        if (index >= 0 && before is not null && after is not null && CharacterOptions.From(before) == CharacterOptions.From(after))
        {
            _characters[index] = _characters[index] with { Settings = after };
            return;
        }
        _characters.RemoveAll(entry => Take(entry.Node == node, () =>
        {
            _characterJumpHeld.Remove(entry.Controller);
            entry.Controller.Destroy();
        }));
        if (after is not null) AddCharacter(node, after);
    }

    private void RefreshPath(Node node, PathSettings? before, PathSettings? after)
    {
        if (before == after) return;
        _pathBodies.RemoveAll(entry => Take(entry.Node == node, entry.Body.Destroy));
        if (after is { Collision: true }) AddPathCollision(node);
        if (after is null) return;
        foreach (var (_, path, follower, _, _) in _followers)
            if (path == node) follower.Spline = ScenePaths.Curve(after);
    }

    private void RefreshFollower(Node node, PathFollowerSettings? before, PathFollowerSettings? after)
    {
        var index = _followers.FindIndex(entry => entry.Node == node);
        if (index < 0 || after is null)
        {
            _followers.RemoveAll(entry => entry.Node == node);
            if (after is not null) AddFollower(node, after);
            return;
        }
        var (_, _, old, _, scale) = _followers[index];
        AddFollower(node, after);
        var added = _followers[^1];
        _followers.RemoveAt(_followers.Count - 1);
        if (before?.StartDistance == after.StartDistance) added.Follower.Distance = Math.Clamp(old.Distance, 0, added.Follower.Spline.Length);
        _followers[index] = added with { OriginalScale = scale };
    }

    private void RefreshWidget(Node node, UiWidgetSettings? before, UiWidgetSettings? after)
    {
        var live = _widgets.GetValueOrDefault(node);
        if (live is not null && before is not null && after is not null && before.Kind == after.Kind)
        {
            LiveValues.Carry(CreateWidget(node, before, _assets), CreateWidget(node, after, _assets), live);
            if (live is Select select && !before.Options.SequenceEqual(after.Options))
            {
                select.Options.Clear();
                select.Options.AddRange(after.Options);
            }
            return;
        }
        if (live is not null)
        {
            _widgets.Remove(node);
            (live.Parent as Container)?.Remove(live);
        }
        if (after is not null) AddWidget(node, after, _assets);
        if (live is not Container old || (_widgets.GetValueOrDefault(node) as Container ?? _application?.Gui.Root) is not { } holder) return;
        foreach (var child in old.Children.ToArray())
        {
            old.Remove(child);
            holder.Add(child);
        }
    }

    private void RefreshTween(Node node, TweenSettings? after)
    {
        _authoredTweens.RemoveAll(entry => Take(entry.Node == node, () => _services.Tweens.Kill(entry.Tween)));
        if (after is not null) AddTween(node, after);
    }

    private void RefreshRagdoll(Node node, HumanoidRagdollSettings? after)
    {
        if (_ragdolls.Remove(node, out var old))
        {
            _ownedModels.RemoveAll(entry => Take(entry.Instance == old.Model.Root, () => entry.Owner.Remove(entry.Instance)));
            Release(node, old.Model, old.Rig);
        }
        if (after is not null) AddRagdoll(node, after);
    }

    private void RefreshVehicle(Node node, VehicleSettings? after)
    {
        SavedMotion? motion = null;
        if (_vehicles.Remove(node, out var old))
        {
            motion = old.Vehicle.Body is { IsDestroyed: false } body ? new(body.LinearVelocity, body.AngularVelocity) : null;
            Release(node, old.Vehicle, old.Visual, old.Sound);
        }
        if (after is null) return;
        AddVehicle(node, after);
        _services.RestoreMotion(node, moved: false, motion);
    }

    private void RefreshAnimator(Node node, AnimatorSettings? before, AnimatorSettings? after)
    {
        if (before is not null && after is not null && _animators.TryGetValue(node, out var live))
        {
            // The same but for what a running animator can take.
            AnimatorSettings Tuned(AnimatorSettings settings) => settings with
            {
                Speed = 1, Loop = false, Play = false, Culling = default, HoldPose = false, UpdateRates = null, Constraints = null,
            };
            if (Tuned(before) == Tuned(after))
            {
                if (before.Speed != after.Speed) live.Speed = after.Speed;
                if (before.Loop != after.Loop && live.Controller is null) live.Loop = after.Loop;
                if (before.Play != after.Play) live.Playing = after.Play;
                if (before.Culling != after.Culling) live.Culling = after.Culling;
                if (before.HoldPose != after.HoldPose) live.HoldPose = after.HoldPose;
                if (before.UpdateRates != after.UpdateRates) live.UpdateRates = after.UpdateRates ?? [];
                if (before.Constraints == after.Constraints) return;
                foreach (var constraint in before.Constraints ?? [])
                    if (live.FindConstraint<AnimatorConstraint>(constraint.Name) is { } old) live.RemoveConstraint(old);
                after.AddConstraints(live, problem => Log.Write(LogLevel.Warning, $"Animator on '{node.Name}': {problem}", new(LogTopic.Game, node)));
                return;
            }
        }
        if (_animators.Remove(node)) node.CountEdit();
        if (after is not null) AddAnimator(node, after);
    }

    private void RefreshDeformable(Node node)
    {
        RemoveDeformable(node);
        AddSimulation(node);
    }

    private void RefreshVideo(Node node, VideoSettings? before, VideoSettings? after)
    {
        if (before == after) return;
        if (before is not null && after is not null && before.File == after.File && GetVideo(node) is { } live)
        {
            if (before.Loop != after.Loop) live.Loop = after.Loop;
            if (before.Volume != after.Volume) live.Volume = after.Volume;
            if (before.Bus != after.Bus) live.Bus = after.Bus;
            return;
        }
        if (_videos.Remove(node, out var player))
        {
            if (node.Runtime.Projector is { } projector && ReferenceEquals(projector.Video, player)) projector.Video = null;
            _services.Videos.Remove(player);
        }
        if (after is { File: { Length: > 0 } file }) AddVideo(node, file, after);
    }
}
