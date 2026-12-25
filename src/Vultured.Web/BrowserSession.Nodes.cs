using Vultured.Player;
using Vultured.Ui;

namespace Vultured.Web;

internal sealed partial class BrowserSession
{
    private Node ReadPrefab(string key)
    {
        var entry = PlayerPackage.PrefabEntry(key);
        if (!_pack.Contains(entry)) throw new FileNotFoundException(PlayerPackage.MissingPrefab(key), key);
        using var data = _pack.Open(entry);
        return SceneDocument.ReadPrefab(data);
    }

    /// <summary>
    /// Creates the runtime side of the nodes' components: once for the whole scene when it loads, and for each subtree a
    /// script adds later, as SceneRuntime does on desktop. Meshes, lights and audio need nothing here: the player finds
    /// them in the tree each frame.
    /// </summary>
    private void AddNodes(RunningScene item, IReadOnlyList<Node> nodes)
    {
        AddWorldText(item.Scene, nodes);
        AddParticles(item, nodes);
        AddTrails(item, nodes);
        foreach (var node in nodes)
        {
            node.Runtime.Light?.Refresh(item.Scene);
            // Each Animator component poses its model through the desktop's Animator, as SceneRuntime creates it.
            if (node.Components?.SpriteRig is not null) item.Scene.RunSpriteRig(node, (changed, settings) => AddAnimator(item, changed, settings));
            if (node.Components?.Animator is { } animator) AddAnimator(item, node, animator);
        }
        AddWidgets(item, nodes);
        AddVideos(item, nodes);
        AddCameras(item, nodes);
    }

    private void AddAnimator(RunningScene item, Node node, AnimatorSettings animator)
    {
        if ((animator.Asset is { } modelKey ? ModelInstance.Bind(item.Renderer.Model(modelKey), node) : item.Scene.BindSpriteRig(node)) is not { } animated) return;
        var player = item.App.Animators[node] = item.Scene.CreateAnimator(animator, animated);
        node.CountEdit();
        // This frame's animators have advanced already, so a model added now would be drawn once in its rest pose.
        if (item.Scripts is not null) player.Evaluate();
    }

    /// <summary>Releases what <see cref="AddNodes"/> and scripts attached to the nodes. Nodes that hold nothing are skipped.</summary>
    private static void RemoveNodes(RunningScene item, IReadOnlyList<Node> list)
    {
        var nodes = list.ToHashSet();
        item.Particles.Remove(item.Scene, nodes);
        item.Trails.Remove(item.Scene, nodes);
        item.Scene.Cables.Remove(list);
        item.Scene.Breakables.Remove(list);
        item.Scene.Ragdolls.Remove(list);
        item.Scene.WorldTexts.RemoveAll(text => nodes.Contains(text.Node));
        foreach (var (monitor, (camera, original, view)) in item.Monitors.ToArray())
        {
            if (!nodes.Contains(monitor) && !nodes.Contains(camera)) continue;
            item.Monitors.Remove(monitor);
            if (monitor.MeshRenderer is { } shown) shown.Material = original;
            if (!nodes.Contains(camera)) continue;
            // Copies of the monitor share the picture that ends with its camera.
            foreach (var node in Scene.AuthoredNodes(item.Scene.Root))
                if (node.MeshRenderer is { } renderer && renderer.Material == view) renderer.Material = original;
        }
        foreach (var node in list)
        {
            item.App.Animators.Remove(node);
            if (node.Runtime.SpriteRig is { } rig) rig.Swapped = null;
            if (item.App.ComponentWidgets.Remove(node, out var widget) && widget.Parent is Container container) container.Remove(widget);
            if (item.App.ComponentVideos.Remove(node, out var video)) item.Videos.Remove(video);
            if (item.CameraViews.Remove(node, out var view))
            {
                item.Scene.Views.Remove(view);
                view.Target?.Dispose();
            }
            item.Scene.Navigation.RemoveAgent(node);
            item.Scene.GrassInteractions.Remove(node);
            item.Sounds.Remove(node);
            item.Ripples.Forget(node);
            if (node.Components?.WorldCanvas is not null) node.Runtime.WorldCanvas!.Disconnect();
            item.App.Forget(node);
        }
    }
}
