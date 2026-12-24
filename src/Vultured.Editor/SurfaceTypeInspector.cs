using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private SurfaceType? _surfaceTypeDraft;

    /// <summary>Edits the draft of the selected surface type. Nothing reaches the file before Save.</summary>
    private void DrawSurfaceType(string key)
    {
        var type = _surfaceTypeDraft!;
        EditorWidgets.Section(EditorIcon.Layers, "Surface type");
        var tag = type.Tag;
        if (EditorWidgets.InputText("Tag", ref tag, 65)) type = type with { Tag = tag };
        ImGui.SetItemTooltip("Free text for scripts, such as Flammable.");
        var tint = type.Tint;
        if (EditorWidgets.ColorEdit4("Tint", ref tint, ColorFlags)) type = type with { Tint = tint };
        ImGui.SetItemTooltip("For scripts, such as the color of dust. Nothing is drawn with it by itself.");
        type = type with
        {
            Friction = DrawOverride("Set friction", "Friction", type.Friction, 0.6f, 10),
            Bounce = DrawOverride("Set bounce", "Bounce", type.Bounce, 0, 1),
            Footsteps = DrawSounds("Footsteps", type.Footsteps),
            Impacts = DrawSounds("Impacts", type.Impacts),
            Slides = DrawSounds("Slides", type.Slides),
            Breaks = DrawSounds("Breaks", type.Breaks),
        };
        var prefab = type.ImpactPrefab;
        if (PickPrefab("Impact prefab", ref prefab)) type = type with { ImpactPrefab = prefab };
        prefab = type.BreakPrefab;
        if (PickPrefab("Break prefab", ref prefab)) type = type with { BreakPrefab = prefab };
        prefab = type.FootstepPrefab;
        if (PickPrefab("Footstep prefab", ref prefab)) type = type with { FootstepPrefab = prefab };
        var lifetime = type.PrefabLifetime;
        if (EditorWidgets.DragFloat("Prefab lifetime (s)", ref lifetime, 0.05f, 0.05f, 600)) type = type with { PrefabLifetime = lifetime };
        type = type with { ImpactDecal = DrawSurfaceDecal("Impact decal", type.ImpactDecal), Marks = DrawSurfaceSoftness(type.Marks) };
        _surfaceTypeDraft = type;

        string? problem = null;
        try { type.Validate(); }
        catch (ArgumentException error) { problem = error.Message; }
        if (problem is not null) EditorWidgets.ErrorText(problem);
        ImGui.BeginDisabled(problem is not null);
        if (EditorWidgets.Action("Save surface type", EditorTone.Primary)) Try(() =>
        {
            using (_project.Lock()) _assets.WriteSurfaceType(key, type, overwrite: true);
            RefreshAssetResources();
            Report($"Saved {key}");
        });
        ImGui.EndDisabled();
    }

    /// <summary>The surface type a collider, tile or terrain layer names. It keeps showing a name that a script registers.</summary>
    private bool PickSurface(ref string? value)
    {
        if (value is { Length: 0 }) value = null;
        var changed = PickAsset("Surface type", "None", ref value, _assetFiles.Where(ProjectAssets.IsSurfaceType));
        ImGui.SetItemTooltip("What it is made of: footsteps, impacts and decals. Friction and bounce set there replace the ones here.");
        return changed;
    }

    private bool PickPrefab(string label, ref string? value) => PickAsset(label, "None", ref value, _assetFiles.Where(ProjectAssets.IsPrefab));

    private static float? DrawOverride(string check, string label, float? value, float initial, float max)
    {
        var on = value is not null;
        if (EditorWidgets.CheckProperty(check, ref on)) value = on ? initial : null;
        if (value is not { } number) return value;
        return EditorWidgets.DragFloat(label, ref number, 0.01f, 0, max) ? number : value;
    }

    private SurfaceSoundSet DrawSounds(string label, SurfaceSoundSet sounds)
    {
        if (!EditorWidgets.TreeSection(EditorIcon.AudioWaveform, $"{label} ({sounds.Clips.Length})###{label}")) return sounds;
        var clips = sounds.Clips;
        for (var index = 0; index < clips.Length; index++)
        {
            ImGui.PushID(index);
            string? clip = clips[index];
            if (PickAsset($"Sound {index + 1}", "Remove", ref clip, _audioClips))
                sounds = sounds with { Clips = clip is null ? [.. clips[..index], .. clips[(index + 1)..]] : [.. clips[..index], clip, .. clips[(index + 1)..]] };
            ImGui.PopID();
        }
        string? added = null;
        if (PickAsset("Add sound", "Choose a sound", ref added, _audioClips) && added is not null) sounds = sounds with { Clips = [.. clips, added] };
        var volume = new Vector2(sounds.MinVolume, sounds.MaxVolume);
        if (EditorWidgets.DragFloat2("Volume range", ref volume, 0.01f, 0, 4)) sounds = sounds with { MinVolume = volume.X, MaxVolume = volume.Y };
        var pitch = new Vector2(sounds.MinPitch, sounds.MaxPitch);
        if (EditorWidgets.DragFloat2("Pitch range", ref pitch, 0.01f, 0.1f, 4)) sounds = sounds with { MinPitch = pitch.X, MaxPitch = pitch.Y };
        if (EditorWidgets.BeginCombo("Bus", MixerBuses.Contains(sounds.Bus) ? sounds.Bus : $"{sounds.Bus} (missing: plays on {AudioMixer.MasterBus})"))
        {
            foreach (var bus in MixerBuses)
                if (EditorWidgets.SelectionRow(bus, bus == sounds.Bus)) sounds = sounds with { Bus = bus };
            ImGui.EndCombo();
        }
        var distance = sounds.ReferenceDistance;
        if (EditorWidgets.DragFloat("Full volume within (m)", ref distance, 0.05f, 0.01f, 1000)) sounds = sounds with { ReferenceDistance = distance };
        ImGui.TreePop();
        return sounds;
    }

    private SurfaceDecal? DrawSurfaceDecal(string label, SurfaceDecal? decal)
    {
        var on = decal is not null;
        if (EditorWidgets.CheckProperty(label, ref on)) decal = on ? new() : null;
        if (decal is null) return null;
        ImGui.PushID(label);
        var image = decal.AlbedoTexture;
        if (AssetCombo("Decal image", "None", ref image, hdr: false)) decal = decal with { AlbedoTexture = image };
        image = decal.NormalTexture;
        if (AssetCombo("Decal normal map", "None", ref image, hdr: false)) decal = decal with { NormalTexture = image };
        var size = decal.Size;
        if (EditorWidgets.DragFloat3("Decal size (m)", ref size, 0.01f, 0.001f, 100)) decal = decal with { Size = size };
        var tint = decal.Tint;
        if (EditorWidgets.ColorEdit4("Decal tint", ref tint, ColorFlags)) decal = decal with { Tint = tint };
        var lifetime = decal.Lifetime;
        if (EditorWidgets.DragFloat("Decal lifetime (s)", ref lifetime, 0.1f, 0.1f, 36000)) decal = decal with { Lifetime = lifetime };
        ImGui.PopID();
        return decal;
    }

    private void DrawSurfaceEffects()
    {
        var settings = _editScene.SurfaceEffects;
        var impacts = settings.Impacts;
        if (EditorWidgets.CheckProperty("Play impacts", ref impacts)) Set(settings with { Impacts = impacts });
        ImGui.SetItemTooltip("Bodies whose colliders name a surface type sound by themselves when they meet.");
        Number("Impact from (m/s)", settings.MinImpactSpeed, value => settings with { MinImpactSpeed = Math.Clamp(value, 0, settings.FullImpactSpeed - 0.01f) });
        Number("Loudest at (m/s)", settings.FullImpactSpeed, value => settings with { FullImpactSpeed = MathF.Max(value, settings.MinImpactSpeed + 0.01f) });
        Count("Impacts per second", settings.MaxImpactsPerSecond, 1000, value => settings with { MaxImpactsPerSecond = value });
        Number("Same pair again after (s)", settings.PairInterval, value => settings with { PairInterval = MathF.Max(value, 0) });
        Count("Voices", settings.MaxVoices, 128, value => settings with { MaxVoices = value });
        var slides = settings.Slides;
        if (EditorWidgets.CheckProperty("Play slides", ref slides)) Set(settings with { Slides = slides });
        Number("Slide from (m/s)", settings.MinSlideSpeed, value => settings with { MinSlideSpeed = MathF.Max(value, 0) });
        Count("Slides at once", settings.MaxSlides, 64, value => settings with { MaxSlides = value });
        var footstep = settings.FootstepEvent;
        DragEdit("footstep event", EditorWidgets.InputText("Footstep event", ref footstep, 65), () => _editScene.SurfaceEffects = settings with { FootstepEvent = footstep });
        ImGui.SetItemTooltip("An animation event with this name plays a footstep of the character. Leave it empty for none.");

        var responses = settings.Responses;
        if (EditorWidgets.TreeSection(EditorIcon.Zap, $"Responses ({responses.Length})###responses"))
        {
            ImGui.TextWrapped("What a pair of surfaces makes in place of their own effects. The most specific pair wins, then the highest speed.");
            for (var index = 0; index < responses.Length; index++)
            {
                ImGui.PushID(index);
                var response = responses[index];
                if (EditorWidgets.TreeSection(EditorIcon.Zap, $"{index + 1}. {Name(response.A)} and {Name(response.B)}###response"))
                {
                    var edited = DrawResponse(response);
                    if (edited != response) Set(settings with { Responses = Replace(responses, index, edited) });
                    if (EditorWidgets.Action("Remove response", EditorTone.Danger)) Set(settings with { Responses = Replace(responses, index, null) });
                    ImGui.TreePop();
                }
                ImGui.PopID();
            }
            if (EditorWidgets.Action("Add response")) Set(settings with { Responses = [.. responses, new()] });
            ImGui.TreePop();
        }

        static string Name(string? surface) => string.IsNullOrEmpty(surface) ? "anything"
            : ProjectAssets.IsSurfaceType(surface) ? Path.GetFileName(surface)[..^SurfaceType.Extension.Length] : surface;

        // Dragging one field is one step of undo.
        void Set(SurfaceEffectSettings changed) => Try(() => MutateSettings("Change surface effects", () => _editScene.SurfaceEffects = changed, mergeUndo: ImGui.IsAnyItemActive()));

        void Number(string label, float value, Func<float, SurfaceEffectSettings> change) =>
            DragEdit(label, EditorWidgets.DragFloat(label, ref value, 0.02f, 0, 1000), () => _editScene.SurfaceEffects = change(value));

        void Count(string label, int value, int max, Func<int, SurfaceEffectSettings> change) =>
            DragEdit(label, EditorWidgets.DragInt(label, ref value, 1, 0, max), () => _editScene.SurfaceEffects = change(Math.Clamp(value, 0, max)));
    }

    private SurfaceResponse DrawResponse(SurfaceResponse response)
    {
        var surface = response.A;
        if (Surface("Surface", ref surface)) response = response with { A = surface };
        surface = response.B;
        if (Surface("Other surface", ref surface)) response = response with { B = surface };
        var speed = response.MinSpeed;
        if (EditorWidgets.DragFloat("From (m/s)", ref speed, 0.05f, 0, 1000)) response = response with { MinSpeed = speed };
        var sounds = response.Sounds is not null;
        if (EditorWidgets.CheckProperty("Own sounds", ref sounds)) response = response with { Sounds = sounds ? new() : null };
        ImGui.SetItemTooltip("On with no sound in the list makes the pair silent.");
        if (response.Sounds is { } set && DrawSounds("Sounds", set) is var edited && edited != set) response = response with { Sounds = edited };
        var prefab = response.Prefab;
        if (PickPrefab("Prefab", ref prefab)) response = response with { Prefab = prefab };
        var decal = DrawSurfaceDecal("Own decal", response.Decal);
        return decal == response.Decal ? response : response with { Decal = decal };

        bool Surface(string label, ref string? value) => PickAsset(label, "Anything", ref value, _assetFiles.Where(ProjectAssets.IsSurfaceType));
    }
}
