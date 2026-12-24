namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] QualityTools() =>
    [
        Sync("project_quality", "Read the project's quality tiers, the cheapest first, and the tier a new player starts with on each platform. No platform tier means the quality of project_options.", true,
            _ => Described(project.Settings.Quality ?? new())),
        Sync("project_quality_set", "Change one quality tier, or add it after the others when its name is new, and choose the platforms' tiers. Omitted values stay. A tier limits what scenes ask for; its neutral values leave them as authored.", false,
            a => Described(project.UpdateQuality(now =>
            {
                if (a.Flag("reset") == true) return null;
                if (a.TextOrNull("tier") is { } name) now = now with { Tiers = Change(now.AllTiers, name, a) };
                return now with { Desktop = Platform("desktop", now.Desktop), Web = Platform("web", now.Web) };

                string? Platform(string argument, string? before) => a.TextOrNull(argument) is not { } tier ? before : tier.Length == 0 ? null : tier;
            }).Quality ?? new()),
            [Value("tier", "Name of the tier to change or add.", false), Value("rename", "New name of the tier.", false), Flag("remove", "Remove the tier.", false),
                Number("position", "Place of the tier in the list, 0 for the cheapest."),
                Number("resolutionScale", "Side of the 3D picture as a share of the window's, 0.25 to 2."),
                Number("shadowResolution", "Factor for shadow maps, 0.25 to 2."), Number("shadowDistance", "Factor for shadow distances, 0 to 4."),
                Number("pointShadows", "Most point lights with shadows, 0 to 4."), Number("spotShadows", "Most spot and area lights with shadows, 0 to 16."),
                Value("softShadows", "Best soft shadows: Low, Medium or High.", false), Flag("rayTracing", "Allow ray tracing.", false),
                Flag("ambientOcclusion", "Allow ambient occlusion.", false), Flag("screenReflections", "Allow screen-space reflections.", false),
                Number("mirrorResolution", "Factor for planar mirrors, 0.125 to 1."), Number("reflectionProbeFaces", "Most probe faces per frame, 0 to 96."),
                Flag("bloom", "Allow bloom.", false), Flag("lightShafts", "Allow god rays and the lens flare.", false), Flag("depthOfField", "Allow depth of field.", false),
                Flag("motionBlur", "Allow motion blur.", false), Flag("fxaa", "Allow FXAA.", false), Value("fog", "Grid of the volumetric fog: Half or Full.", false),
                Number("lodBias", "Factor for level-of-detail distances, 0.25 to 4."), Number("animationPoses", "Most characters that take a new pose in one frame, 1 to 10000."), Number("textureMemory", "Megabytes the textures may take, 64 to 65536; the largest means no limit."), Value("lights2D", "Soft shadows of 2D lights: Low, Medium or High.", false),
                Value("desktop", "Tier of new players of the desktop export; empty follows project_options.", false),
                Value("web", "Tier of new players of the web export; empty follows project_options.", false),
                Flag("reset", "Go back to Low, Medium, High and Ultra and ignore the other arguments.", false)]),
    ];

    private static object Described(ProjectQuality quality) => new { tiers = quality.AllTiers, quality.Desktop, quality.Web };

    private static List<QualityTier> Change(IReadOnlyList<QualityTier> before, string name, System.Text.Json.JsonElement a)
    {
        var tiers = before.ToList();
        var index = tiers.FindIndex(tier => tier.Is(name));
        if (a.Flag("remove") == true)
        {
            if (index < 0) throw new ArgumentException($"There is no quality tier '{name}'.");
            tiers.RemoveAt(index);
            return tiers;
        }
        var now = index < 0 ? new QualityTier(name) : tiers[index];
        var changed = now with
        {
            Name = a.TextOrNull("rename") ?? now.Name,
            ResolutionScale = a.Number("resolutionScale") ?? now.ResolutionScale,
            ShadowResolution = a.Number("shadowResolution") ?? now.ShadowResolution,
            ShadowDistance = a.Number("shadowDistance") ?? now.ShadowDistance,
            PointShadows = Whole("pointShadows") ?? now.PointShadows,
            SpotShadows = Whole("spotShadows") ?? now.SpotShadows,
            SoftShadows = Choice(a, "softShadows", now.SoftShadows),
            RayTracing = a.Flag("rayTracing") ?? now.RayTracing,
            AmbientOcclusion = a.Flag("ambientOcclusion") ?? now.AmbientOcclusion,
            ScreenReflections = a.Flag("screenReflections") ?? now.ScreenReflections,
            MirrorResolution = a.Number("mirrorResolution") ?? now.MirrorResolution,
            ReflectionProbeFaces = Whole("reflectionProbeFaces") ?? now.ReflectionProbeFaces,
            Bloom = a.Flag("bloom") ?? now.Bloom,
            LightShafts = a.Flag("lightShafts") ?? now.LightShafts,
            DepthOfField = a.Flag("depthOfField") ?? now.DepthOfField,
            MotionBlur = a.Flag("motionBlur") ?? now.MotionBlur,
            Fxaa = a.Flag("fxaa") ?? now.Fxaa,
            Fog = Choice(a, "fog", now.Fog),
            LodBias = a.Number("lodBias") ?? now.LodBias,
            AnimationPoses = Whole("animationPoses") ?? now.AnimationPoses,
            TextureMemory = Whole("textureMemory") ?? now.TextureMemory,
            Lights2D = Choice(a, "lights2D", now.Lights2D),
        };
        if (index < 0) tiers.Add(changed);
        else tiers[index] = changed;
        if (Whole("position") is { } place)
        {
            tiers.Remove(changed);
            tiers.Insert(Math.Clamp(place, 0, tiers.Count), changed);
        }
        return tiers;

        int? Whole(string argument) => a.Number(argument) is { } value ? (int)value : null;
    }
}
