using System.Numerics;
using System.Text.Json.Nodes;

namespace Vultured;

/// <summary>
/// A copy of a node subtree: names, transforms, component settings, behaviours with their saved fields, and the meshes and
/// textures assigned to its components, which both sides share. Every copied node has its own ID, and references between
/// the copied nodes follow. <see cref="Reset"/> takes the copy back to what the source holds.
/// </summary>
internal sealed class NodeCopy
{
    private readonly (Node Source, Node Copy)[] _nodes;
    private readonly Dictionary<Guid, Guid> _ids = [];

    public NodeCopy(Node source)
    {
        _nodes = Scene.AuthoredNodes(source).Select(node => (node, new Node(node.Name))).ToArray();
        Reset();
    }

    public Node Root => _nodes[0].Copy;
    public IEnumerable<Node> Nodes => _nodes.Select(pair => pair.Copy);

    /// <summary>
    /// Takes the copy back to the source under new IDs, or under <paramref name="ids"/> that an earlier copy had. When the
    /// source has another number of nodes by now, only the root takes its old one.
    /// </summary>
    public void Reset(Guid[]? ids = null)
    {
        for (var index = 0; index < _nodes.Length; index++)
        {
            var (source, copy) = _nodes[index];
            _ids[source.Id] = copy.Id = ids is not null && (index == 0 || ids.Length == _nodes.Length) ? ids[index] : Guid.NewGuid();
        }
        // Detach everything first: the copy's nodes may have been moved under each other or out of the subtree.
        foreach (var (_, copy) in _nodes)
        {
            copy.Parent?.Remove(copy);
            while (copy.Children.Count > 0) copy.Remove(copy.Children[^1]);
        }
        var copies = _nodes.ToDictionary(pair => pair.Source, pair => pair.Copy);
        foreach (var (source, copy) in _nodes)
        {
            Write(source, copy);
            foreach (var child in source.Children)
                if (copies.TryGetValue(child, out var copied)) copy.Add(copied);
        }
    }

    private void Write(Node source, Node copy)
    {
        copy.MotionCut = true;
        copy.Name = source.Name;
        copy.Tag = source.Tag;
        copy.Visible = source.ShownByAuthor;
        copy.PrefabSource = source.PrefabSource;
        copy.LayerMask = source.LayerMask;
        copy.Swing = null;
        (copy.Transform.Position, copy.Transform.Rotation) = source.OwnPose;
        copy.Transform.Scale = source.Transform.Scale;
        copy.Behaviours.Clear();
        copy.Behaviours.AddRange(source.Behaviours);
        copy.BehaviourFields = source.BehaviourFields?.ToDictionary(pair => pair.Key, pair => Fields(pair.Value), StringComparer.Ordinal);

        // Empty first, which drops the runtime halves with whatever state they gathered.
        copy.Components = null;
        copy.Components = source.Components is { } components ? References(components) : null;
        if (source.MeshRenderer is { } renderer) copy.MeshRenderer!.CopyFrom(renderer);
        if (source.Runtime.Decal?.Material is { } decal) copy.Runtime.Decal!.Material = decal;
        if (source.Runtime.Sprite is { } sprite) 
            (copy.Runtime.Sprite!.Texture, copy.Runtime.Sprite.NormalMap, copy.Runtime.Sprite.EmissionMap) = (sprite.Texture, sprite.NormalMap, sprite.EmissionMap);
        if (source.Runtime.SpriteRig is { } rig)
            (copy.Runtime.SpriteRig!.Rig, copy.Runtime.SpriteRig.Texture, copy.Runtime.SpriteRig.NormalMap, copy.Runtime.SpriteRig.EmissionMap) =
                (rig.Assigned, rig.Texture, rig.NormalMap, rig.EmissionMap);
        if (source.Runtime.Light2D?.Cookie is { } cookie2D) copy.Runtime.Light2D!.Cookie = cookie2D;
        if (source.Runtime.Tilemap is { } map)
            (copy.Runtime.Tilemap!.Tileset, copy.Runtime.Tilemap.Texture, copy.Runtime.Tilemap.NormalMap) = (map.AssignedTileset, map.Texture, map.NormalMap);
        if (source.Runtime.PostVolume?.LutTexture is { } lut) copy.Runtime.PostVolume!.LutTexture = lut;
        if (source.Runtime.Light is { } light)
        {
            if (light.Cookie is { } cookie) copy.Runtime.Light!.Cookie = cookie;
            if (light.CubeCookie is { } cube) copy.Runtime.Light!.CubeCookie = cube;
            if (light.Profile is { } profile) copy.Runtime.Light!.Profile = profile;
        }
#if !VULTURED_BROWSER
        if (source.Runtime.Projector?.Image is { } image) copy.Runtime.Projector!.Image = image;
#endif
    }

    private JsonObject Fields(JsonObject source)
    {
        var fields = source.DeepClone().AsObject();
        foreach (var (_, value) in fields)
            if (value is JsonObject reference && reference[ScriptValue.NodeKey] is JsonValue id)
                reference[ScriptValue.NodeKey] = Reference(id.GetValue<string>());
        return fields;
    }

    private NodeComponents References(NodeComponents components) => components with
    {
        Animator = components.Animator is { Constraints: { } constraints } animator
            ? animator with { Constraints = [.. constraints.Select(constraint => constraint.MapNodes(Reference))] } : components.Animator,
        Joint = components.Joint is { } joint ? joint with { BodyA = Reference(joint.BodyA), BodyB = Reference(joint.BodyB) } : null,
        Joint2D = components.Joint2D is { } flatJoint ? flatJoint with { BodyA = Reference(flatJoint.BodyA), BodyB = Reference(flatJoint.BodyB) } : null,
        Follower = components.Follower is { } follower ? follower with { PathNode = Reference(follower.PathNode) } : null,
        Camera = components.Camera is { } camera ? camera with { MonitorNode = Reference(camera.MonitorNode) } : null,
        Camera2D = components.Camera2D is { } flat ? flat with { TargetNode = Reference(flat.TargetNode) } : null,
        VirtualCamera = components.VirtualCamera is { } shot
            ? shot with { FollowNode = Reference(shot.FollowNode), LookAtNode = Reference(shot.LookAtNode), PathNode = Reference(shot.PathNode) } : null,
        PhotoMode = components.PhotoMode is { } photo ? photo with { SubjectNode = Reference(photo.SubjectNode) } : null,
        Dialogue = components.Dialogue is { } talk ? talk with { ActorNode = Reference(talk.ActorNode) } : null,
        Cutscene = components.Cutscene is { } cutscene
            ? cutscene with { Steps = [.. cutscene.Steps.Select(step => step with { TargetNode = Reference(step.TargetNode), ToNode = Reference(step.ToNode) })] } : null,
        Ripple = components.Ripple is { } ripple ? ripple with { WaterNode = Reference(ripple.WaterNode) } : null,
        ElectricArc = components.ElectricArc is { } arc
            ? arc with { EndNode = Reference(arc.EndNode), PathNode = Reference(arc.PathNode) } : null,
        Cable = components.Cable is { } cable ? cable with { StartNode = Reference(cable.StartNode), EndNode = Reference(cable.EndNode) } : null,
    };

    /// <summary>The copy of the node <paramref name="id"/> names; an ID outside the copied subtree stays.</summary>
    private string? Reference(string? id) =>
        Guid.TryParse(id, out var source) && _ids.TryGetValue(source, out var copy) ? copy.ToString() : id;
}
