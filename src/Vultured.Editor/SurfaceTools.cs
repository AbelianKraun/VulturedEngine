using System.Text.Json;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] SurfaceTools() =>
    [
        Sync("surface_type_read", "Read a .surfacetype file: friction, bounce, sound sets, prefabs, decal, tag and tint.", true, a =>
            new { asset = a.Text("asset"), surface = Assets.ReadSurfaceType(a.Text("asset")) }, [AssetPath()]),
        Sync("surface_type_set", "Create or change a .surfacetype file. Colliders, tiles and terrain layers name it in surface.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var exists = File.Exists(Assets.TextureFile(key));
            var type = exists ? Assets.ReadSurfaceType(key) : new();
            if (a.TryGetProperty("settings", out var settings)) type = Changed(type, settings);
            Assets.WriteSurfaceType(key, type, overwrite: exists);
            return new { asset = key, surface = type };
        }, [Value("asset", $"Path relative to Assets, ending in {SurfaceType.Extension}."),
            new Parameter("settings", "object", "tag, tint {x, y, z, w}, friction, bounce, footsteps, impacts, slides and breaks {clips, minVolume, maxVolume, minPitch, maxPitch, bus, referenceDistance}, "
                + "impactPrefab, breakPrefab, footstepPrefab, prefabLifetime and impactDecal {albedoTexture, normalTexture, size {x, y, z}, tint {x, y, z, w}, lifetime}.", false)]),
        Change("surface_effects_set", "Set what a scene plays when surfaces meet, and return it.", (scene, a) =>
        {
            var next = Merge(scene.SurfaceEffects, a.TryGetProperty("settings", out var settings) ? settings : null);
            Assets.ValidateSurfaceEffects(next);
            return scene.SurfaceEffects = next;
        }, [new Parameter("settings", "object", "impacts, minImpactSpeed, fullImpactSpeed, maxImpactsPerSecond, pairInterval, maxVoices, slides, minSlideSpeed, maxSlides, footstepEvent, "
            + "and responses [{a, b, minSpeed, sounds, prefab, decal}], which replace the whole list.", false)]),
    ];

    /// <summary>A sound set or a decal keeps the fields the patch leaves out, so one pitch can change without naming the clips again.</summary>
    private static SurfaceType Changed(SurfaceType type, JsonElement patch) => Merge(type, patch) with
    {
        Footsteps = Part(patch, "footsteps", type.Footsteps) ?? new(),
        Impacts = Part(patch, "impacts", type.Impacts) ?? new(),
        Slides = Part(patch, "slides", type.Slides) ?? new(),
        Breaks = Part(patch, "breaks", type.Breaks) ?? new(),
        ImpactDecal = Part(patch, "impactDecal", type.ImpactDecal),
    };

    private static T? Part<T>(JsonElement patch, string name, T? current) where T : class, new() =>
        !patch.TryGetProperty(name, out var part) ? current : part.ValueKind == JsonValueKind.Null ? null : Merge(current ?? new(), part);
}
