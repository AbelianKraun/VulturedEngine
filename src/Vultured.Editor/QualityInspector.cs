using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private const string AsOptions = "As the player options";
    private ProjectQuality _qualityDraft = new();
    private int _qualityTier;

    /// <summary>The project's quality tiers and the one each platform starts with. Saved with the other project settings.</summary>
    private void DrawQuality()
    {
        if (!EditorWidgets.SectionCard(EditorIcon.Settings, "Quality")) return;
        ImGui.TextWrapped("The tiers of App.Quality and the settings menu, the cheapest first. A tier limits what scenes ask for; at its neutral values they are drawn as authored.");
        var tiers = _qualityDraft.AllTiers.ToList();
        _qualityDraft = _qualityDraft with
        {
            Desktop = TierCombo("Desktop default", _qualityDraft.Desktop, tiers, AsOptions),
            Web = TierCombo("Web default", _qualityDraft.Web, tiers, AsOptions),
        };

        _qualityTier = Math.Clamp(_qualityTier, 0, tiers.Count - 1);
        if (EditorWidgets.BeginCombo("Tier", tiers[_qualityTier].Name))
        {
            for (var i = 0; i < tiers.Count; i++)
                if (EditorWidgets.SelectionRow(tiers[i].Name, i == _qualityTier)) _qualityTier = i;
            ImGui.EndCombo();
        }
        var before = tiers[_qualityTier];
        var tier = Edited(before);
        var changed = tier != before;
        if (changed)
        {
            tiers[_qualityTier] = tier;
            // The platforms and the player options follow a tier to its new name.
            if (tier.Name != before.Name)
            {
                _qualityDraft = _qualityDraft with { Desktop = Renamed(_qualityDraft.Desktop), Web = Renamed(_qualityDraft.Web) };
                _optionsDraft = _optionsDraft with { Quality = Renamed(_optionsDraft.Quality)! };
            }
        }
        if (EditorWidgets.Action("Duplicate tier"))
        {
            var name = tier.Name + " copy";
            for (var i = 2; tiers.Exists(other => other.Is(name)); i++) name = $"{tier.Name} copy {i}";
            tiers.Insert(++_qualityTier, tier with { Name = name });
            changed = true;
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(tiers.Count < 2);
        if (EditorWidgets.Action("Remove tier", EditorTone.Danger))
        {
            tiers.RemoveAt(_qualityTier);
            _qualityDraft = _qualityDraft with { Desktop = Without(_qualityDraft.Desktop), Web = Without(_qualityDraft.Web) };
            changed = true;
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        var custom = _qualityDraft.Tiers is not null || changed;
        if (EditorWidgets.Action("Standard tiers"))
        {
            if (custom) ImGui.OpenPopup("Replace the tiers?");
            else (_qualityDraft, changed) = (new(), false);
        }
        if (EditorWidgets.BeginDialog("Replace the tiers?", 380))
        {
            ImGui.TextWrapped("Replace every tier of this project with the standard ones? The platforms go back to the player options too. Nothing is saved until you save the project settings.");
            if (EditorWidgets.Dialog("Replace", EditorTone.Danger))
            {
                (_qualityDraft, changed) = (new(), false);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (EditorWidgets.CancelDialog()) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        if (changed) _qualityDraft = _qualityDraft with { Tiers = tiers };
        // The tier of the player options may be the one removed.
        var left = _qualityDraft.AllTiers;
        if (!left.Any(other => other.Is(_optionsDraft.Quality))) _optionsDraft = _optionsDraft with { Quality = left[^1].Name };

        string? Renamed(string? platform) => platform is not null && before.Is(platform) ? tier.Name : platform;
        string? Without(string? platform) => platform is not null && tier.Is(platform) ? null : platform;
    }

    /// <summary>A choice of tier names, with an entry for none when <paramref name="none"/> has a label.</summary>
    private static string? TierCombo(string label, string? value, IReadOnlyList<QualityTier> tiers, string? none = null)
    {
        if (!EditorWidgets.BeginCombo(label, value ?? none ?? "")) return value;
        if (none is not null && EditorWidgets.SelectionRow(none, value is null)) value = null;
        foreach (var tier in tiers)
            if (EditorWidgets.SelectionRow(tier.Name, value is not null && tier.Is(value))) value = tier.Name;
        ImGui.EndCombo();
        return value;
    }

    private static QualityTier Edited(QualityTier tier)
    {
        var name = tier.Name;
        if (EditorWidgets.InputText("Tier name", ref name, 64)) tier = tier with { Name = name };
        Slider("Resolution scale", tier.ResolutionScale, QualityTier.MinResolutionScale, QualityTier.MaxResolutionScale, value => tier with { ResolutionScale = value });
        Slider("Shadow resolution", tier.ShadowResolution, 0.25f, 2, value => tier with { ShadowResolution = value });
        Slider("Shadow distance", tier.ShadowDistance, 0, 4, value => tier with { ShadowDistance = value });
        Whole("Point light shadows", tier.PointShadows, LocalShadowMath.PointCapacity, value => tier with { PointShadows = value });
        Whole("Spot light shadows", tier.SpotShadows, LocalShadowMath.ConeCapacity, value => tier with { SpotShadows = value });
        var soft = tier.SoftShadows;
        if (EnumCombo("Soft shadows up to", ref soft)) tier = tier with { SoftShadows = soft };
        Check("Allow ray tracing", tier.RayTracing, value => tier with { RayTracing = value });
        Check("Allow ambient occlusion", tier.AmbientOcclusion, value => tier with { AmbientOcclusion = value });
        Check("Allow screen reflections", tier.ScreenReflections, value => tier with { ScreenReflections = value });
        Slider("Mirror resolution", tier.MirrorResolution, 0.125f, 1, value => tier with { MirrorResolution = value });
        Whole("Probe faces per frame", tier.ReflectionProbeFaces, QualityTier.MaxProbeFaces, value => tier with { ReflectionProbeFaces = value });
        Check("Allow bloom", tier.Bloom, value => tier with { Bloom = value });
        Check("Allow light shafts and flare", tier.LightShafts, value => tier with { LightShafts = value });
        Check("Allow depth of field", tier.DepthOfField, value => tier with { DepthOfField = value });
        Check("Allow motion blur", tier.MotionBlur, value => tier with { MotionBlur = value });
        Check("Allow FXAA", tier.Fxaa, value => tier with { Fxaa = value });
        var fog = tier.Fog;
        if (EnumCombo("Fog detail", ref fog)) tier = tier with { Fog = fog };
        Slider("Level-of-detail distance", tier.LodBias, QualityTier.MinLodBias, QualityTier.MaxLodBias, value => tier with { LodBias = value });
        Whole("Animated poses per frame", tier.AnimationPoses, QualityTier.MaxAnimationPoses, value => tier with { AnimationPoses = Math.Max(1, value) });
        var limited = tier.TextureMemory < QualityTier.MaxTextureMemory;
        if (EditorWidgets.CheckProperty("Limit texture memory", ref limited))
            tier = tier with { TextureMemory = limited ? 1536 : QualityTier.MaxTextureMemory };
        if (limited)
            Whole("Texture memory (MB)", tier.TextureMemory, QualityTier.MaxTextureMemory - 1, value => tier with { TextureMemory = Math.Max(QualityTier.MinTextureMemory, value) });
        var lights = tier.Lights2D;
        if (EnumCombo("2D light shadows", ref lights)) tier = tier with { Lights2D = lights };
        return tier;

        void Slider(string label, float value, float min, float max, Func<float, QualityTier> set)
        {
            if (EditorWidgets.SliderFloat(label, ref value, min, max)) tier = set(Math.Clamp(value, min, max));
        }

        void Whole(string label, int value, int max, Func<int, QualityTier> set)
        {
            if (EditorWidgets.InputInt(label, ref value)) tier = set(Math.Clamp(value, 0, max));
        }

        void Check(string label, bool value, Func<bool, QualityTier> set)
        {
            if (EditorWidgets.CheckProperty(label, ref value)) tier = set(value);
        }
    }
}
