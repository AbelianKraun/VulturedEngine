using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private const string AssetPayload = "VULTURED_ASSET";
    private string? _draggedAsset;

    /// <summary>
    /// A model or prefab being dragged over the Scene View: a real node that follows the cursor, as in Unity. Dropping
    /// records it as one undo step from <see cref="Before"/>; leaving the view or cancelling removes it unrecorded.
    /// </summary>
    private sealed record DropPreview(string Key, Node Node, SceneEditState Before, Aabb LocalBounds, HashSet<Node> Nodes);

    private DropPreview? _dropPreview;

    /// <summary>Makes the asset row just drawn a drag source for the scene and the hierarchy.</summary>
    private void DragAssetSource(string asset)
    {
        if (AssetDrop.Kind(asset) == AssetDropKind.None || !ImGui.BeginDragDropSource()) return;
        _draggedAsset = asset;
        ImGui.SetDragDropPayload(AssetPayload, IntPtr.Zero, 0);
        ImGui.TextUnformatted(EditorWidgets.Label(AssetIcon(asset), DisplayName(Path.GetFileName(asset))));
        ImGui.EndDragDropSource();
    }

    /// <summary>The Scene View image as a drop target for assets and scripts; call right after drawing it.</summary>
    private unsafe void AcceptSceneDrop(Vector2 min, Vector2 size)
    {
        var hovered = false;
        if (Editing && ImGui.BeginDragDropTarget())
        {
            const ImGuiDragDropFlags flags = ImGuiDragDropFlags.AcceptBeforeDelivery | ImGuiDragDropFlags.AcceptNoDrawDefaultRect;
            var payload = ImGui.AcceptDragDropPayload(AssetPayload, flags);
            var key = payload.NativePtr != null ? _draggedAsset : null;
            if (key is null)
            {
                payload = ImGui.AcceptDragDropPayload(ScriptPayload, flags);
                key = payload.NativePtr != null ? _draggedScript : null;
            }
            if (key is not null)
            {
                hovered = true;
                var delivered = payload.IsDelivery();
                try { HoverSceneDrop(key, min, size, delivered); }
                catch (Exception error)
                {
                    CancelDropPreview();
                    Report(error.GetBaseException().Message, error: true);
                }
            }
            ImGui.EndDragDropTarget();
        }
        if (!hovered) CancelDropPreview();
    }

    private void HoverSceneDrop(string key, Vector2 min, Vector2 size, bool delivered)
    {
        var ray = _viewCamera.ScreenPointToRay(ImGui.GetIO().MousePos - min, size);
        var kind = AssetDrop.Kind(key);
        if (AssetDrop.Places(kind))
        {
            PlaceDropPreview(key, ray);
            if (delivered) CommitDropPreview();
            return;
        }
        var hit = FirstHit(ray, new HashSet<Node>());
        var target = hit is { } found && AuthoredOwner(found.Node) is { Parent: not null } owner ? owner : null;
        if (target?.MeshRenderer?.Mesh is not null && kind is AssetDropKind.Material or AssetDropKind.Texture
            || target is not null && kind is AssetDropKind.Script or AssetDropKind.Audio)
            DebugDraw.Box(WorldBounds([target]), Accent);
        if (!delivered) return;
        switch (kind)
        {
            case AssetDropKind.Script when target is not null:
                AttachScript(key, [target]);
                break;
            case AssetDropKind.Audio:
                DropAudio(key, target, hit?.Point ?? AssetDrop.Ground(ray) ?? _viewPivot);
                break;
            case AssetDropKind.Material or AssetDropKind.Texture when target is not null:
                DropMaterial(key, target);
                break;
            default:
                Report($"Drop {DisplayName(Path.GetFileName(key))} on an object in the Scene View.", error: true);
                break;
        }
    }

    private void PlaceDropPreview(string key, Ray ray)
    {
        if (_dropPreview?.Key != key)
        {
            CancelDropPreview();
            var before = SceneEditState.Capture(_editScene);
            var node = AssetDrop.Instantiate(_project, _assets, _editScene, key);
            try { _graphics.Bind(_editScene); }
            catch
            {
                node.Parent?.Remove(node);
                throw;
            }
            var bounds = WorldBounds([node]);
            var origin = node.WorldMatrix.Translation;
            _dropPreview = new(key, node, before, new Aabb(bounds.Min - origin, bounds.Max - origin), Subtree(node).ToHashSet());
        }
        var preview = _dropPreview;
        var position = FirstHit(ray, preview.Nodes) is { } hit
            ? AssetDrop.OnSurface(hit.Point, Vector3.Dot(hit.Normal, ray.Direction) > 0 ? -hit.Normal : hit.Normal, preview.LocalBounds)
            : AssetDrop.Ground(ray) is { } ground ? AssetDrop.OnSurface(ground, Vector3.UnitY, preview.LocalBounds)
            : ray.GetPoint(MathF.Max(1, Vector3.Distance(_viewCamera.Position, _viewPivot)));
        if (SnapIncrements) position = TransformSnapping.ToGrid(position, _preferences.SnapMove) with { Y = position.Y };
        preview.Node.Transform.Position = position;
    }

    private void CommitDropPreview()
    {
        if (_dropPreview is not { } preview) return;
        _dropPreview = null;
        _history.EndGesture();
        _history.Record($"Add {preview.Node.Name}", preview.Before, SceneEditState.Capture(_editScene));
        _selection.Replace(preview.Node.Id);
        Report($"Added {preview.Node.Name}");
    }

    private void CancelDropPreview()
    {
        if (_dropPreview is not { } preview) return;
        _dropPreview = null;
        preview.Node.Parent?.Remove(preview.Node);
        Try(() => _graphics.Bind(_editScene));
    }

    /// <summary>A hierarchy row as a drop target for assets: models and prefabs go in or beside it, the rest apply to its node.</summary>
    private unsafe void AcceptHierarchyAssetDrop(Node node)
    {
        if (_draggedAsset is not { } key || !ImGui.BeginDragDropTarget()) return;
        var payload = ImGui.AcceptDragDropPayload(AssetPayload, ImGuiDragDropFlags.AcceptBeforeDelivery | ImGuiDragDropFlags.AcceptNoDrawDefaultRect);
        if (payload.NativePtr != null)
        {
            var kind = AssetDrop.Kind(key);
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            var zone = AssetDrop.Places(kind)
                ? AssetDrop.Zone(ImGui.GetIO().MousePos.Y, min.Y, max.Y, node.Parent is not null) : HierarchyDropZone.Inside;
            var draw = ImGui.GetWindowDrawList();
            var color = Color(Accent);
            if (zone == HierarchyDropZone.Inside) draw.AddRect(min, max, color, 0, ImDrawFlags.None, 2 * Scale);
            else
            {
                var y = zone == HierarchyDropZone.Before ? min.Y : max.Y;
                draw.AddLine(new(min.X, y), new(max.X, y), color, 2 * Scale);
            }
            if (payload.IsDelivery()) Try(() => DropOnNode(key, kind, node, zone));
        }
        ImGui.EndDragDropTarget();
    }

    private void DropOnNode(string key, AssetDropKind kind, Node node, HierarchyDropZone zone)
    {
        switch (kind)
        {
            case AssetDropKind.Model or AssetDropKind.Prefab:
                Mutate($"Add {DisplayName(Path.GetFileName(key))}", () =>
                {
                    var created = AssetDrop.Instantiate(_project, _assets, _editScene, key);
                    AssetDrop.Insert(created, node, zone);
                    _graphics.Bind(_editScene);
                    _selection.Replace(created.Id);
                });
                break;
            case AssetDropKind.Material or AssetDropKind.Texture:
                DropMaterial(key, node);
                break;
            case AssetDropKind.Audio:
                DropAudio(key, node, node.WorldMatrix.Translation);
                break;
        }
    }

    /// <summary>Assigns a material, or the material made from a texture, to <paramref name="target"/>'s Mesh Renderer.</summary>
    private void DropMaterial(string key, Node target)
    {
        if (target.Components?.MeshRenderer is null)
        {
            Report($"{target.Name} has no Mesh Renderer to take a material.", error: true);
            return;
        }
        var material = AssetDrop.Kind(key) == AssetDropKind.Texture ? AssetDrop.MaterialFor(_assets, key) : key;
        Mutate($"Assign {DisplayName(Path.GetFileName(material))} to {target.Name}", () =>
        {
            _assets.AssignMaterial(target, material);
            _graphics.Bind(_editScene);
        }, nodes: [target]);
        if (material != key) RefreshLists();
        Report($"Assigned {DisplayName(Path.GetFileName(material))} to {target.Name}");
    }

    /// <summary>An Audio Source for <paramref name="clip"/> on <paramref name="target"/>, or on a new node at <paramref name="position"/>.</summary>
    private void DropAudio(string clip, Node? target, Vector3 position)
    {
        if (target is not null)
            MutateNode($"Add audio source to {target.Name}", target, () => AssetDrop.AddAudio(target, clip));
        else
            Mutate($"Add audio source {Path.GetFileNameWithoutExtension(clip)}", () =>
                _selection.Replace(AssetDrop.CreateAudioSource(_editScene, clip, position).Id));
    }
}
