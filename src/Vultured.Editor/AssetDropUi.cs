using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private const string AssetPayload = "VULTURED_ASSET";
    private string? _draggedAsset;
    /// <summary>The images dragged with <see cref="_draggedAsset"/>, when there are several: the frames of an animation.</summary>
    private string[] _draggedImages = [];
    /// <summary>The regions of <see cref="_draggedAsset"/> dragged from the Sprite slicer.</summary>
    private string[] _draggedRegions = [];
    /// <summary>The images picked with Ctrl or Shift in the asset browser.</summary>
    private readonly HashSet<string> _selectedImages = [];
    private string? _pressedImage;

    /// <summary>Ctrl+click adds an image to the picked ones or takes it out, and Shift+click adds those up to it. False for a plain click, which picks one asset.</summary>
    private bool SelectMoreImages(string asset)
    {
        var io = ImGui.GetIO();
        if (!io.KeyCtrl && !io.KeyShift && _selectedImages.Count > 1 && _selectedImages.Contains(asset))
        {
            // The press may begin a drag of all of them.
            _pressedImage = asset;
            return true;
        }
        if (!io.KeyCtrl && !io.KeyShift || !ProjectAssets.IsRasterImage(asset))
        {
            _selectedImages.Clear();
            return false;
        }
        if (_selectedImages.Count == 0 && _selectedAsset is { } first && ProjectAssets.IsRasterImage(first)) _selectedImages.Add(first);
        if (io.KeyShift && AssetBrowserView.ImagesBetween(_assetEntries.Entries, _selectedAsset, asset) is { Length: > 0 } between) _selectedImages.UnionWith(between);
        else if (!_selectedImages.Add(asset)) _selectedImages.Remove(asset);
        return true;
    }

    /// <summary>
    /// A model or prefab being dragged over the Scene View: a real node that follows the cursor, as in Unity. Dropping
    /// records it as one undo step from <see cref="Before"/>; leaving the view or cancelling removes it unrecorded.
    /// </summary>
    private sealed record DropPreview(string Key, Node Node, SceneEditState Before, Aabb LocalBounds, HashSet<Node> Nodes);

    private DropPreview? _dropPreview;
    /// <summary>The asset of this drag that could not be placed. It is not tried again on every frame.</summary>
    private string? _failedDrop;

    /// <summary>Makes the asset row just drawn a drag source for the scene and the hierarchy.</summary>
    private void DragAssetSource(string asset)
    {
        if (AssetDrop.Kind(asset) == AssetDropKind.None || !ImGui.BeginDragDropSource()) return;
        _draggedAsset = asset;
        _draggedRegions = [];
        _draggedImages = _selectedImages.Count > 1 && _selectedImages.Contains(asset) ? [.. _selectedImages] : [];
        ImGui.SetDragDropPayload(AssetPayload, IntPtr.Zero, 0);
        ImGui.TextUnformatted(EditorWidgets.Label(AssetIcon(asset), _draggedImages.Length > 1 ? $"Animation of {_draggedImages.Length} images" : DisplayName(Path.GetFileName(asset))));
        ImGui.EndDragDropSource();
    }

    /// <summary>Ends a drag from the asset browser. A press on one of several picked images that became no drag leaves only that one.</summary>
    private void EndAssetDrag()
    {
        if (_pressedImage is { } pressed && _draggedImages.Length == 0)
        {
            _selectedImages.Clear();
            Try(() => SelectAsset(pressed));
        }
        _pressedImage = _draggedAsset = _failedDrop = null;
        _draggedImages = _draggedRegions = [];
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
                try { if (key != _failedDrop) HoverSceneDrop(key, min, size, delivered); }
                catch (Exception error)
                {
                    _failedDrop = key;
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
            PlaceDropPreview(key, ray, min, size);
            if (delivered) CommitDropPreview();
            return;
        }
        if (kind == AssetDropKind.Texture && (View2D || _draggedImages.Length > 1 || _draggedRegions.Length > 0 || FirstHit(ray, _dropPreview?.Nodes ?? [])?.Node is null))
        {
            PlaceSpritePreview(key, ray, min, size);
            if (delivered) CommitSpriteDrop();
            return;
        }
        CancelDropPreview();
        var hit = FirstHit(ray, new HashSet<Node>());
        var target = hit?.Node is { } found && AuthoredOwner(found) is { Parent: not null } owner ? owner : null;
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

    private void PlaceDropPreview(string key, Ray ray, Vector2 min, Vector2 size)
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
        if (View2D)
        {
            var at = SceneView2D.Point(_viewCamera, ImGui.GetIO().MousePos - min, size);
            at = _grid2D is not null ? SnapPoint(at) : SnapIncrements ? new(TransformSnapping.Increment(at.X, _preferences.SnapMove), TransformSnapping.Increment(at.Y, _preferences.SnapMove)) : at;
            preview.Node.Transform.Position = new(at, preview.Node.Transform.Position.Z);
            return;
        }
        var position = FirstHit(ray, preview.Nodes) is { } hit
            ? AssetDrop.OnSurface(hit.Point, hit.Normal, preview.LocalBounds)
            : AssetDrop.Ground(ray) is { } ground ? AssetDrop.OnSurface(ground, Vector3.UnitY, preview.LocalBounds)
            : ray.GetPoint(MathF.Max(1, Vector3.Distance(_viewCamera.Position, _viewPivot)));
        if (SnapIncrements) position = TransformSnapping.ToGrid(position, _preferences.SnapMove) with { Y = position.Y };
        preview.Node.Transform.Position = position;
    }

    /// <summary>A sprite that follows the pointer on the plane of the scene, with its lower left corner on the 2D grid.</summary>
    private void PlaceSpritePreview(string key, Ray ray, Vector2 min, Vector2 size)
    {
        if (_dropPreview?.Key != key)
        {
            CancelDropPreview();
            var before = SceneEditState.Capture(_editScene);
            var node = SpriteCreation.Sprite(_editScene, _assets, null, key, _draggedRegions.FirstOrDefault(), Vector2.Zero, SceneView2D.PixelsPerUnit(_editScene));
            try { _graphics.Bind(_editScene); }
            catch
            {
                node.Parent?.Remove(node);
                throw;
            }
            _dropPreview = new(key, node, before, WorldBounds([node]), Subtree(node).ToHashSet());
        }
        var preview = _dropPreview;
        if (!View2D)
        {
            // Where the ray meets the plane of the sprites, unless the view looks along it.
            var along = MathF.Abs(ray.Direction.Z) > 0.05f ? -ray.Origin.Z / ray.Direction.Z : 0;
            preview.Node.Transform.Position = along > 0 ? ray.GetPoint(along) with { Z = 0 } : AssetDrop.Ground(ray) ?? _viewPivot;
            return;
        }
        var at = SceneView2D.Point(_viewCamera, ImGui.GetIO().MousePos - min, size);
        var corner = new Vector2(preview.LocalBounds.Min.X, preview.LocalBounds.Min.Y);
        preview.Node.Transform.Position = new(SnapPoint(at + corner) - corner, 0);
    }

    /// <summary>Drops the sprite, or in its place the animation of all the images or regions that were dragged.</summary>
    private void CommitSpriteDrop()
    {
        if (_dropPreview is { } preview && (_draggedImages.Length > 1 || _draggedRegions.Length > 1))
        {
            var (at, density) = (preview.Node.Transform.Position, preview.Node.Components!.Sprite!.PixelsPerUnit);
            CancelDropPreview();
            var node = AnimateDropped(_editScene, preview.Key, null, new(at.X, at.Y), density);
            node.Transform.Position = at;
            _graphics.Bind(_editScene);
            _dropPreview = preview with { Node = node };
        }
        CommitDropPreview();
    }

    private Node AnimateDropped(Scene scene, string key, Node? parent, Vector2 at, float pixelsPerUnit)
    {
        SpriteCreation.Frames frames;
        if (_draggedRegions.Length > 1) frames = new(key, _draggedRegions);
        else
        {
            using (_project.Lock()) frames = SpriteCreation.FramesOf(_assets, _draggedImages);
            RefreshLists();
        }
        return SpriteCreation.Animated(scene, _assets, parent, frames, at, pixelsPerUnit);
    }

    private void CommitDropPreview()
    {
        if (_dropPreview is not { } preview) return;
        _dropPreview = null;
        if (EditingPrefab)
        {
            // The preview came last, so the prefab's own root is the first.
            PrefabDocument.Adopt(_editScene, _editScene.Root.Children.First(node => !node.Transient).Id);
            AddPreviewLight();
        }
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
            case AssetDropKind.Texture when node.Components?.MeshRenderer is null:
                Mutate($"Add {DisplayName(Path.GetFileName(key))}", () =>
                {
                    var (at, density) = (node.WorldMatrix.Translation, SceneView2D.PixelsPerUnit(_editScene));
                    var sprite = _draggedImages.Length > 1 || _draggedRegions.Length > 1 ? AnimateDropped(_editScene, key, node, new(at.X, at.Y), density)
                        : SpriteCreation.Sprite(_editScene, _assets, node, key, _draggedRegions.FirstOrDefault(), new(at.X, at.Y), density);
                    _graphics.Bind(_editScene);
                    _selection.Replace(sprite.Id);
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
