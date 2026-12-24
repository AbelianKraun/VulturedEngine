namespace Vultured;

/// <summary>
/// How a scene is drawn: exposure, lens and post effects, fog, screen-space lighting, outlines, sky and custom passes.
/// The renderer reads the settings of the scene it draws every frame, so a behaviour changes them through
/// <see cref="Scene.Rendering"/>. <see cref="Scene.Clear"/> restores the defaults.
/// </summary>
public sealed class SceneRendering
{
    internal SceneRendering Copy() => (SceneRendering)MemberwiseClone();

    /// <summary>The quality the renderer draws this copy with. The scene's own settings always have the neutral one.</summary>
    internal QualityTier Tier { get; set; } = QualityTier.Authored;

    /// <summary>What an open photo mode puts over the settings, for its own camera.</summary>
    internal PhotoGrade? Photo { get; set; }

    /// <summary>Brightness multiplier applied before tone mapping.</summary>
    public float Exposure { get; set; } = 0.6f;

    /// <summary>How much of the blurred glow around bright areas is added. 0 disables bloom's effect.</summary>
    public float BloomStrength { get; set; } = 0.06f;

    /// <summary>Brightness of the light shafts around the sun. 0 skips the pass.</summary>
    public float GodRayStrength { get; set; } = 0.4f;

    /// <summary>Brightness of the lens flare ghosts and halo. 0 skips the pass.</summary>
    public float LensFlareStrength { get; set; } = 0.25f;

    /// <summary>Lens effects, colour grading, antialiasing and the Canvas2D backdrop. <see cref="View.PostProcessing"/> overrides it per view.</summary>
    public PostProcessSettings PostProcessing { get; set; } = new();

    public VolumetricFogSettings Fog { get; } = new();

    /// <summary>Ground-truth ambient occlusion and screen-space reflections.</summary>
    public ScreenSpaceSettings ScreenSpace { get; set; } = new();

    /// <summary>Point lights with a shadow map at once, the strongest first. At most 4.</summary>
    public int PointShadowBudget { get; set; } = LocalShadowMath.PointCapacity;

    /// <summary>Distance from the camera in metres where point light shadows have faded out.</summary>
    public float PointShadowDistance { get; set; } = 60f;

    /// <summary>Spot and area lights with a shadow map at once, the strongest first. At most 16.</summary>
    public int SpotShadowBudget { get; set; } = LocalShadowMath.DefaultConeBudget;

    /// <summary>Distance from the camera in metres where spot and area light shadows have faded out.</summary>
    public float SpotShadowDistance { get; set; } = 60f;

    /// <summary>Samples for the point, spot and area lights whose shadow softness is above zero.</summary>
    public SoftShadowQuality SoftShadowQuality { get; set; } = SoftShadowQuality.Medium;

    /// <summary>
    /// Faces of Reflection probe pictures drawn per frame, shared by all probes; a picture has six. 0 takes no new
    /// pictures. A probe that has none yet always gets its first at once.
    /// </summary>
    public int ReflectionProbeFaceBudget { get; set; } = 1;

    public RayTracingSettings RayTracing { get; set; } = new();

    public OutlineSettings Outlines { get; set; } = new();

    /// <summary>
    /// How transparent meshes blend: sorted by distance, or averaged per pixel whatever their order, for panes that cross.
    /// The active scene's choice applies to additive scenes too.
    /// </summary>
    public TransparencyMode Transparency { get; set; }

    /// <summary>
    /// How large meshes count when their level of detail is chosen: 2 keeps each level up to twice the distance. Multiplies the
    /// quality tier's <see cref="QualityTier.LodBias"/> and each <see cref="MeshRenderer.LodBias"/>. The active scene's applies
    /// to additive scenes too.
    /// </summary>
    public float LodBias { get; set; } = 1;

    /// <summary>
    /// How many levels simpler than the mesh its shadow is drawn. 0 takes the same level; more saves time, and a mesh may then
    /// put small dark patches on itself.
    /// </summary>
    public int ShadowLodOffset { get; set; }

    /// <summary>
    /// The most seconds the loading screen stays while the textures its cameras see get sharp; 0 starts the scene at once. The
    /// desktop player and Play in the editor wait, before the first update of the scripts. See <see cref="TextureStreaming"/>.
    /// </summary>
    public float TextureWaitSeconds { get; set; } = 5;

    /// <summary>
    /// What orders sprites of the same sorting layer and order: distance, or height for a top-down game. The active
    /// scene's choice applies to the sprites of additive scenes too.
    /// </summary>
    public SpriteSortMode SpriteSort { get; set; }

    /// <summary>
    /// What lights the lit sprites and tilemaps: the scene's lights and the 2D lights, or only the 2D ones. The active
    /// scene's choice applies to additive scenes too.
    /// </summary>
    public SpriteLighting SpriteLighting { get; set; }

    /// <summary>
    /// Shows normals, overdraw, shadow cascades and so on in place of the lit picture, in every view that has no
    /// <see cref="View.DebugView"/> of its own. For development: scenes do not save it.
    /// </summary>
    public DebugView DebugView { get; set; }

    /// <summary>Skin diffusion radius in world units, for materials with <see cref="MaterialLayers.Subsurface"/>.</summary>
    public float SubsurfaceRadius { get; set; } = 0.035f;

    /// <summary>Subsurface scattering strength, from 0 to 1.</summary>
    public float SubsurfaceStrength { get; set; } = 1f;

    /// <summary>Exponential fog density for world text, in inverse metres. Uses the scene's horizon colour.</summary>
    public float WorldTextFogDensity { get; set; }

    /// <summary>
    /// Enables the physical sky, aerial perspective and lighting driven by local solar time. An HDR <see cref="Skybox"/>
    /// takes precedence. Application advances this clock from simulation time.
    /// </summary>
    public TimeOfDay? TimeOfDay { get; set; }

#if !VULTURED_BROWSER
    /// <summary>
    /// Equirectangular HDR image drawn as the sky and used for ambient and reflected light.
    /// Null (the default) uses the procedural sky with clouds. The sun still lights the scene on top of it.
    /// </summary>
    public EnvironmentMap? Skybox { get; set; }

#endif
    /// <summary>Asset key <see cref="SceneSerializer"/> saves for <see cref="Skybox"/>; the host resolves it on load.</summary>
    public string? SkyboxKey { get; set; }

#if !VULTURED_BROWSER
    /// <summary>Fullscreen passes, applied in list order within each stage and independently for each view.</summary>
    public List<CustomPostPass> CustomPostProcessing { get; } = [];
#endif
}
