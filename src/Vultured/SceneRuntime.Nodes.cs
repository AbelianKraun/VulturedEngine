using System.Numerics;
using Vultured.Animation;
using Vultured.Physics;
using Vultured.Ui;

namespace Vultured;

public sealed partial class SceneRuntime
{
    private readonly SceneRuntimeResources _assets;
    private readonly Dictionary<Node, List<IDisposable>> _nodeResources = [];
    private readonly List<(Node Node, ITween Tween)> _authoredTweens = [];
    private readonly List<(Node Node, PhysicsJoint Joint)> _joints = [];
    private readonly List<(Node Node, PhysicsBody Body)> _pathBodies = [];
    private readonly List<TilemapBodies> _tilemaps = [];

    /// <summary>
    /// Creates the runtime side of the nodes' components: once for the whole scene when it starts, and for each subtree a
    /// script adds later. The nodes are already in the scene, parents first.
    /// </summary>
    private void AddNodes(IReadOnlyList<Node> nodes)
    {
        _assets.BindNodes?.Invoke(nodes);
        foreach (var node in nodes)
        {
            if (node.Components is not { } components) continue;
            if (components.NavAgent is { } nav) AddNavAgent(node, nav);
            AddPresentation(node);
            if (components.Particles is { } particles) AddParticles(_scene, node, particles, _assets);
            if (components.Trail is { } trail)
                _trails.Add(_scene, node, trail, trail.Texture is { } trailTexture ? ResolveTexture(trailTexture, _assets) : null);
            if (components.Flame is { } flame) AddFlame(_scene, node, flame);
            _audio.Add(node);
            if (components.Body is { } body) AddBody(node, body);
            if (components.Breakable is not null) _scene.Breakables.Adopt(node);
            if (components.Character is { } character) AddCharacter(node, character);
            if (components.Path is { Collision: true }) AddPathCollision(node);
            if (components.Tilemap is not null) _tilemaps.Add(new(node));
            if (components.Follower is { } follower) AddFollower(node, follower);
            if (components.Widget is { } widget) AddWidget(node, widget, _assets);
            if (components.Tween is { } tween) AddTween(node, tween);
            if (components.Ragdoll is { } ragdoll) AddRagdoll(node, ragdoll);
            if (components.Vehicle is { } vehicle) AddVehicle(node, vehicle);
            if (components.SpriteRig is not null) RunSpriteRig(node);
            if (components.Animator is { } animator) AddAnimator(node, animator);
        }
        SyncTilemaps();
        AddMainViewForOffscreenCameras();
        // These refer to other nodes, which exist by now.
        foreach (var node in nodes)
        {
            BindMonitor(node);
            AddSimulation(node);
            if (node.Components?.Joint is { } joint) AddJoint(node, joint);
            if (node.Components?.Video is { File: { Length: > 0 } file } video) AddVideo(node, file, video);
        }
    }

    private void AddNavAgent(Node node, NavAgentSettings settings)
    {
        var agent = _scene.Navigation.AddAgent(node);
        agent.Destination = settings.Destination;
        agent.Speed = settings.Speed;
        agent.TurnSpeed = settings.TurnSpeed;
    }

    /// <summary>An animator for the model of its settings, or for the Sprite rig of the node. One with neither plays nothing.</summary>
    private void AddAnimator(Node node, AnimatorSettings settings)
    {
        var model = settings.Asset is { } key ? ModelInstance.Bind(ReadModel(key, _assets), node) : _scene.BindSpriteRig(node);
        if (model is null) return;
        var player = _animators[node] = _scene.CreateAnimator(settings, model);
        node.CountEdit();
        // This frame's animators have advanced already, so a model added now would be drawn once in its rest pose.
        if (_scripts is not null) player.Evaluate();
    }

    private void RunSpriteRig(Node node) => _scene.RunSpriteRig(node, (changed, settings) => RefreshAnimator(changed, null, settings));

    private void AddVideo(Node node, string file, VideoSettings settings)
    {
        var path = _assets.AssetPath(file);
        if (!File.Exists(path))
        {
            Log.Write(LogLevel.Warning, $"Video on '{node.Name}': file '{file}' does not exist.", new(LogTopic.Game, node));
            return;
        }
        var player = _services.Videos.Open(path);
        player.Loop = settings.Loop;
        player.Volume = settings.Volume;
        player.Bus = settings.Bus;
        if (node.Runtime.Projector is { } projector) projector.Video = player;
        else player.BindMaterial(node);
        if (_widgets.GetValueOrDefault(node) is Image image) player.BindImage(image);
        if (settings.Autoplay) player.Play();
        _videos.Add(node, player);
    }

    /// <summary>
    /// Releases everything <see cref="AddNodes"/> and scripts attached to the nodes. Nodes that hold nothing are skipped, so
    /// it also cleans up after an <see cref="AddNodes"/> that failed halfway. The GPU may still draw them this frame, so their
    /// GPU resources go through the device's deferred queue.
    /// </summary>
    private void RemoveNodes(IReadOnlyList<Node> list)
    {
        if (_disposed) return;
        var nodes = list.ToHashSet();
        // While their bodies are still there.
        _scene.Breakables.Remove(list);
        _scene.Ragdolls.Remove(list);
        foreach (var node in list)
        {
            _scene.Navigation.RemoveAgent(node);
            _scene.GrassInteractions.Remove(node);
            _animators.Remove(node);
            if (node.Runtime.SpriteRig is { } rig) rig.Swapped = null;
            _nextRipple.Remove(node);
            RemoveDeformable(node);
            if (node.Components?.WorldCanvas is not null) node.Runtime.WorldCanvas!.Disconnect();
            if (_videos.Remove(node, out var player))
            {
                if (node.Runtime.Projector is { } projector && ReferenceEquals(projector.Video, player)) projector.Video = null;
                _services.Videos.Remove(player);
            }
            if (_widgets.Remove(node, out var widget) && widget.Parent is Container container) container.Remove(widget);
        }
        _followers.RemoveAll(item => nodes.Contains(item.Node));
        _authoredTweens.RemoveAll(item => Release(item.Node, () => _services.Tweens.Kill(item.Tween)));
        _particles.Remove(_scene, nodes);
        _trails.Remove(_scene, nodes);
        _flames.RemoveAll(item => Release(item.Node, () => _scene.Flames.Remove(item.Flame)));
        foreach (var node in list) _audio.Remove(node);
        _joints.RemoveAll(item => item.Joint.IsDestroyed || Release(item.Node, item.Joint.Destroy));
        _bodies.RemoveAll(item => Release(item.Node, () =>
        {
            _splashes.Forget(item.Body);
            _kinematicPoses.Remove(item.Body);
            item.Body.Destroy();
        }));
        _pathBodies.RemoveAll(item => Release(item.Node, item.Body.Destroy));
        _tilemaps.RemoveAll(item => Release(item.Node, item.Destroy));
        _characters.RemoveAll(item => Release(item.Node, () =>
        {
            _characterJumpHeld.Remove(item.Controller);
            item.Controller.Destroy();
        }));
        _services.Scene2D.Remove(list);
        _scene.Cables.Remove(list);
        RemovePresentation(nodes);
        _ownedModels.RemoveAll(item => Release(item.Owner, () => item.Owner.Remove(item.Instance)));
        foreach (var node in list)
        {
            _ragdolls.Remove(node);
            _vehicles.Remove(node);
            if (_nodeResources.Remove(node, out var resources)) DisposeReversed(resources);
        }
        _assets.ReleaseNodes?.Invoke(list);

        bool Release(Node node, Action release)
        {
            if (!nodes.Contains(node)) return false;
            release();
            return true;
        }
    }

    /// <summary>Gives the tiles that changed their colliders.</summary>
    private void SyncTilemaps()
    {
        foreach (var map in _tilemaps) map.Sync(_scene, () => _services.Physics);
    }

    /// <summary>Disposes <paramref name="resource"/> when <paramref name="node"/> leaves the scene, or with the scene.</summary>
    private T OwnBy<T>(Node node, T resource) where T : IDisposable
    {
        if (!_nodeResources.TryGetValue(node, out var resources)) _nodeResources[node] = resources = [];
        resources.Add(resource);
        return resource;
    }

    private static void DisposeReversed(List<IDisposable> resources)
    {
        for (var index = resources.Count - 1; index >= 0; index--) resources[index].Dispose();
    }

    /// <summary>What the runtime holds per node, for tests of leaks.</summary>
    internal int TrackedNodes => _particles.Count + _trails.Count + _flames.Count + _audio.Count + _bodies.Count + _characters.Count
        + _animators.Count + _ragdolls.Count + _followers.Count + _ownedModels.Count + _videos.Count + _vehicles.Count + _widgets.Count
        + _cameraViews.Count + _authoredTexts.Count + _monitorMaterials.Count + _deformables.Count + _nextRipple.Count + _splashes.Tracked
        + _characterJumpHeld.Count + _nodeResources.Count + _authoredTweens.Count + _joints.Count + _pathBodies.Count + _tilemaps.Count + _kinematicPoses.Count
        + _services.Scene2D.Tracked + _scene.Breakables.Tracked + _scene.Ragdolls.Tracked;
}
