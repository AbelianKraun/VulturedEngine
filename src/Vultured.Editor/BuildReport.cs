namespace Vultured.Editor;

internal sealed record BuildWarning(string Scene, string Feature, string Message, string? Node = null, Guid? NodeId = null);
internal sealed record BuildAssetSize(string Asset, long Bytes, int Entries);

/// <summary>Cooked payload sizes before ZIP headers and web transport compression.</summary>
internal sealed record BuildReport(string Platform, BuildWarning[] Warnings, BuildAssetSize[] Assets, long PackBytes, BuildShaders? Shaders = null)
{
    public const string FileName = "build-report.json";
    public long AssetBytes => Assets.Sum(asset => asset.Bytes);

    internal static BuildAssetSize[] Measure(IEnumerable<BuildAsset> assets, IReadOnlyDictionary<string, string> entries) =>
        assets.GroupBy(asset => asset.Key, StringComparer.Ordinal)
            .Select(group => new BuildAssetSize(group.Key,
                group.Sum(asset => new FileInfo(entries[asset.Entry]).Length), group.Count()))
            .OrderByDescending(asset => asset.Bytes).ThenBy(asset => asset.Asset, StringComparer.Ordinal).ToArray();

    internal static BuildWarning[] Preflight(Workspace project, string[]? scenes)
    {
        using var locked = project.Lock();
        var settings = project.Settings;
        var names = scenes ?? settings.Build?.Scenes ?? [settings.StartupScene, .. settings.Build?.Additive ?? []];
        if (names.Length == 0) throw new ArgumentException("Include at least one scene.");
        var files = names.Distinct(StringComparer.Ordinal).Select(project.Load).ToArray();
        var assets = new ProjectAssets(project.Assets);
        SceneFile[] content = [.. files, .. BuildExport.SpawnablePrefabs(project, assets, files, settings.Build?.ExtraAssets ?? [])];
        return [.. content.SelectMany(WebWarnings),
            .. ShaderCook.WebWarnings(BuildExport.Requested(project, assets, content, settings.Build?.ExtraAssets ?? [], []), content, assets)];
    }

    internal static bool UsesPhysX(NodeComponents? c) => c is { Body: not null } or { Character: not null }
        or { Joint: not null } or { Path.Collision: true } or { Ragdoll: not null } or { Vehicle: not null };

    /// <summary>A hidden probe is not baked.</summary>
    private static bool Visible(Node? node)
    {
        for (; node is not null; node = node.Parent)
            if (!node.Visible) return false;
        return true;
    }

    internal static IEnumerable<BuildWarning> WebWarnings(SceneFile file)
    {
        var scene = file.Scene;
        var rendering = scene.Rendering;
        if (scene.Landscape is { } land && (land.Grass is not null || land.Conifers || land.Broadleaves || land.Bushes))
            yield return new(file.Name, "Landscape", "The browser draws the terrain without its grass, trees and bushes.");
        if (scene.Lighting.CumulusClouds)
            yield return new(file.Name, "Cumulus clouds", "The browser uses the regular volumetric cloud shape.");
        if (rendering.SkyboxKey is { Length: > 0 })
            yield return new(file.Name, "HDR skybox", "The browser uses the procedural sky.");
        else if (rendering.TimeOfDay is not null)
            yield return new(file.Name, "Time of day", "The physical sky, moon and stars are unavailable.");
        if (rendering.PostProcessing.DepthOfField)
            yield return new(file.Name, "Depth of field", "The browser keeps the entire image in focus.");
        if (rendering.PostProcessing.MotionBlur)
            yield return new(file.Name, "Motion blur", "The browser omits velocity-based blur.");
        if (rendering.RayTracing is { Shadows: true } or { Reflections: true } or { DiffuseGlobalIllumination: true })
            yield return new(file.Name, "Ray tracing", "The browser uses raster lighting without hardware ray tracing.");
        if (scene.Weather is { } weather && (weather.Profile == nameof(WeatherPreset.Storm) || weather.Schedule?.Entries.Any(entry => entry.Profile == nameof(WeatherPreset.Storm)) == true))
            yield return new(file.Name, "Lightning", "Storm flashes illuminate the sky without a visible bolt.");

        foreach (var node in SceneEditing.Traverse(scene.Root))
        {
            if (node.Components is not { } c) continue;
            BuildWarning Warning(string feature, string message) => new(file.Name, feature, message, node.Name, node.Id);
            if (UsesPhysX(c))
                yield return Warning("PhysX", "The browser provides geometric queries and a simple character controller, without PhysX simulation.");
            if (c.Water is { Waves: WaterWaves.Ocean, Preset: WaterPreset.Realistic })
                yield return Warning("Realistic ocean", "This surface disappears on the web. Choose a non-FFT ocean preset.");
            if (c.ForceZone is { AffectBodies: true, AffectCharacters: false, AffectParticles: false } or { AffectBodies: true, Mode: ForceZoneMode.Conveyor })
                yield return Warning("Force zone", "The browser simulates no bodies: the zone pushes only characters and particles.");
            if (c.Cable is { Mode: CableMode.Simulated, In2D: false })
                yield return Warning("Cable", "The browser simulates no 3D bodies: the cable swings and meets boxes, spheres and capsules, but it pulls nothing and passes through mesh colliders.");
            if (c.PostVolume is { DepthOfField: true } or { MotionBlur: true })
                yield return Warning("Post volume", "The browser omits the volume's depth of field and motion blur.");
            if (c.ReflectionProbe is { Mode: ReflectionProbeMode.Realtime })
                yield return Warning("Reflection probe", "The browser keeps the probe's baked picture: it takes none at runtime.");
            if (c.ReflectionProbe is not null && Visible(node) && scene.Reflections?.Find(BakeIds.Of(node)) is null)
                yield return Warning("Reflection probe", "The probe has no baked picture, so the browser reflects the sky here. Bake the reflection probes again.");
            if (c.PointLight is { CastShadows: true } && rendering.PointShadowBudget > 0)
                yield return Warning("Point shadows", "Point lights illuminate objects and fog without casting shadows.");
            if (c is { SpotLight.CastShadows: true } or { AreaLight.CastShadows: true } && rendering.SpotShadowBudget > 0)
                yield return Warning("Spot and area shadows", "Spot and area lights illuminate objects, and spot lights fog, without casting shadows.");
            if (c.CharacterRagdoll is not null)
                yield return Warning("Ragdoll", "The browser simulates no 3D bodies: the character stays animated, and neither falls nor flinches.");
            if (c.ElectricArc is not null)
                yield return Warning("Electric arc", "The browser omits the arc ribbon.");
            if (c.Camera is { Main: false, OutputWidth: 0 })
                yield return Warning("Screen view", "The browser window shows only the main camera. Give this camera an output size to render it into a texture.");
        }
    }
}
