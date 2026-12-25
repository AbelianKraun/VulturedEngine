using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    /// <summary>The Sprite rig fields that need the rig, the image or the project.</summary>
    private bool DrawSpriteRigField(IReadOnlyList<Node> nodes, ComponentType type, ComponentField field, JsonObject settings)
    {
        var (name, node) = (field.Name, nodes[0]);
        var label = ComponentEditing.FieldLabel(type, name);
        switch (name)
        {
            case "rig":
                var key = settings[name]?.GetValue<string>();
                if (PickAsset(label, "None", ref key, _assetFiles.Where(ProjectAssets.IsSpriteRig))) settings[name] = string.IsNullOrEmpty(key) ? null : key;
                if (key is not { Length: > 0 }) return true;
                if (EditorWidgets.Action("Open in Rig editor")) Try(() => OpenRig(key));
                if (nodes.Count == 1 && MissingBones(node) is > 0 and var missing)
                {
                    ImGui.SameLine();
                    BoneAction(missing == 1 ? "Add 1 bone" : $"Add {missing} bones", "Add bones of " + node.Name, () => node.Runtime.SpriteRig!.CreateBones(),
                        "Makes nodes of the bones, to pose the character in the scene and to hang other objects from it. The game makes those that are not there.");
                }
                if (nodes.Count == 1 && node.Runtime.SpriteRig is { MovedBones: > 0 } posed)
                {
                    BoneAction("Bones to rest", "Bones to rest of " + node.Name, () => posed.ResetBones(),
                        "Puts the bones where the rig has them. Bones in a scene keep their places when the rest pose of the rig changes.");
                }
                return true;
            case "texture":
                var image = settings[name]?.GetValue<string>();
                if (AssetCombo(label, "The rig's own", ref image, hdr: false)) settings[name] = image;
                return true;
            case "parts":
                DrawRigParts(node, settings);
                return true;
            case "sortingLayer" or "orderInLayer":
                return DrawSpriteField(node, type, field, settings);
            default:
                return false;
        }
    }

    /// <summary>A button that changes the nodes of the bones, which Play does not let the editor add or keep.</summary>
    private void BoneAction(string label, string step, Action edit, string tooltip)
    {
        ImGui.BeginDisabled(_play is not null);
        if (EditorWidgets.Action(label)) Try(() => Mutate(step, edit));
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.DelayShort))
            EditorWidgets.SetTooltip(_play is null ? tooltip : "Stop Play to change this.");
    }

    private static int MissingBones(Node node) => node.Runtime.SpriteRig is { Rig: { } rig }
        ? ModelHierarchy.Match(SpriteRigModel.Of(rig), node).Count(bone => bone is null) : 0;

    /// <summary>What each part shows in place of the rig and its clips.</summary>
    private void DrawRigParts(Node node, JsonObject settings)
    {
        if (node.Runtime.SpriteRig is not { Rig: { } rig } sprites) return;
        var own = settings["parts"]?.Deserialize<SpriteRigPartSettings[]>(Workspace.Json) ?? [];
        if (!EditorWidgets.TreeSection(EditorIcon.Layers, $"Parts ({rig.Parts.Length})###parts")) return;
        var next = own;
        foreach (var part in rig.Parts)
        {
            ImGui.PushID(part.Name);
            var before = own.FirstOrDefault(each => each.Part == part.Name) ?? new() { Part = part.Name };
            var after = before;
            const string clip = "By the rig and its clips", none = "Nothing";
            if (EditorWidgets.BeginCombo(part.Name, before.Sprite is null ? clip : before.Sprite.Length == 0 ? none : before.Sprite))
            {
                if (EditorWidgets.SelectionRow(clip, before.Sprite is null)) after = after with { Sprite = null };
                if (EditorWidgets.SelectionRow(none, before.Sprite is "")) after = after with { Sprite = "" };
                foreach (var sprite in part.Sprites.Select(each => each.Key).Union(sprites.DrawnTexture?.Sprites?.Regions.Select(region => region.Name) ?? []))
                    if (EditorWidgets.SelectionRow($"{sprite}##sprite", before.Sprite == sprite)) after = after with { Sprite = sprite };
                ImGui.EndCombo();
            }
            if (EditorWidgets.TreeSection(EditorIcon.Settings, "Order and tint"))
            {
                var ordered = before.Order is not null;
                if (EditorWidgets.CheckProperty("Own order", ref ordered)) after = after with { Order = ordered ? sprites.GetOrder(part.Name) : null };
                if (after.Order is { } order && EditorWidgets.DragInt("Order", ref order, 0.1f)) after = after with { Order = order };
                var tint = before.Tint;
                if (EditorWidgets.ColorEdit4("Tint", ref tint)) after = after with { Tint = tint };
                ImGui.TreePop();
            }
            if (after != before) next = [.. next.Where(each => each.Part != part.Name), .. after.IsDefault ? Array.Empty<SpriteRigPartSettings>() : [after]];
            ImGui.PopID();
        }
        if (!ReferenceEquals(next, own)) settings["parts"] = JsonSerializer.SerializeToNode(next, Workspace.Json);
        ImGui.TreePop();
    }

    private static void DrawRigOutline(Node node, SpriteRig rig)
    {
        var color = new Vector4(0.37f, 0.82f, 1, 0.95f);
        if (!rig.Bounds.IsEmpty)
        {
            var (min, max) = (rig.Bounds.Min, rig.Bounds.Max);
            ReadOnlySpan<Vector3> corners = [min, new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z)];
            for (var index = 0; index < corners.Length; index++) DebugDraw.Line(corners[index], corners[(index + 1) % corners.Length], color);
        }
        if (rig.Rig is not { } asset || !Matrix4x4.Invert(node.WorldMatrix, out _)) return;
        var rest = asset.RestPose();
        for (var bone = 0; bone < asset.Bones.Length && bone < rig.Matrices.Length; bone++)
        {
            var tip = Vector2.Transform(new Vector2(asset.Bones[bone].Length, 0), rest[bone]);
            var (from, to) = (Vector3.Transform(new(rest[bone].Translation, 0), rig.Matrices[bone]), Vector3.Transform(new(tip, 0), rig.Matrices[bone]));
            DebugDraw.Line(from, to, new(1, 0.85f, 0.35f, 1));
        }
    }

    /// <summary>Makes a rig of an image beside it, and opens it.</summary>
    private void MakeRig(string texture)
    {
        var sheet = _assets.ReadSprites(texture);
        var stem = Path.ChangeExtension(texture, null).Replace('\\', '/');
        var key = stem + SpriteRigAsset.Extension;
        for (var number = 2; File.Exists(_assets.TextureFile(key)); number++) key = $"{stem}-{number}{SpriteRigAsset.Extension}";
        _assets.WriteSpriteRig(key, RigEditing.Starter(texture, sheet, SceneView2D.PixelsPerUnit(_editScene)), overwrite: false);
        _scanProject = true;
        RefreshLists();
        OpenRig(key);
    }

    private void AddRigToScene(string key) => Mutate("Add " + Path.GetFileName(key), () =>
    {
        var node = RigEditing.Create(_editScene, _assets, null, key, new(_viewCamera.Position.X, _viewCamera.Position.Y));
        _graphics.Bind(_editScene);
        _selection.Replace(node.Id);
    });
}
