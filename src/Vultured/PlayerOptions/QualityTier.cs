namespace Vultured;

/// <summary>How finely the volumetric fog is computed.</summary>
public enum FogDetail
{
    /// <summary>Half as many cells across and down, for a quarter of the cost and softer light shafts.</summary>
    Half,
    Full,
}

/// <summary>
/// A named set of render settings, such as Low or Ultra. A tier limits what a scene asks for and never turns on what the
/// scene leaves off; every value starts at the one that changes nothing, so a tier names only what it changes. The scene's
/// own <see cref="Scene.Rendering"/> stays as authored. <see cref="QualityControl"/> applies it.
/// </summary>
/// <param name="Name">What the settings menu shows and <see cref="PlayerOptions.Quality"/> holds.</param>
public sealed record QualityTier(string Name)
{
    public const float MinResolutionScale = 0.25f, MaxResolutionScale = 2, MinLodBias = 0.25f, MaxLodBias = 4;

    /// <summary>
    /// Side of the 3D picture as a share of the window's, from 0.25 to 2. The GUI and Canvas2D stay sharp. Views with a
    /// texture and pixel-perfect 2D cameras keep their size.
    /// </summary>
    public float ResolutionScale { get; init; } = 1;

    /// <summary>
    /// Factor for the sun's shadow map, from 0.25 to 2. Below 1 the maps of point, spot and area lights shrink too, in
    /// halves down to 64 texels.
    /// </summary>
    public float ShadowResolution { get; init; } = 1;
    /// <summary>Factor for how far from the camera the sun and the lights cast shadows, from 0 to 4.</summary>
    public float ShadowDistance { get; init; } = 1;
    /// <summary>The most point lights with shadows at once, from 0 to 4.</summary>
    public int PointShadows { get; init; } = LocalShadowMath.PointCapacity;
    /// <summary>The most spot and area lights with shadows at once, from 0 to 16.</summary>
    public int SpotShadows { get; init; } = LocalShadowMath.ConeCapacity;
    /// <summary>The best <see cref="SceneRendering.SoftShadowQuality"/> to draw.</summary>
    public SoftShadowQuality SoftShadows { get; init; } = SoftShadowQuality.High;

    /// <summary>False leaves out ray-traced shadows, reflections and global illumination.</summary>
    public bool RayTracing { get; init; } = true;
    public bool AmbientOcclusion { get; init; } = true;
    /// <summary>False leaves out screen-space reflections.</summary>
    public bool ScreenReflections { get; init; } = true;
    /// <summary>Factor for the resolution of planar mirrors, from 0.125 to 1.</summary>
    public float MirrorResolution { get; init; } = 1;
    /// <summary>The most faces of realtime reflection probes drawn per frame, from 0 to 96.</summary>
    public int ReflectionProbeFaces { get; init; } = MaxProbeFaces;

    public bool Bloom { get; init; } = true;
    /// <summary>False leaves out god rays and the lens flare.</summary>
    public bool LightShafts { get; init; } = true;
    public bool DepthOfField { get; init; } = true;
    public bool MotionBlur { get; init; } = true;
    public bool Fxaa { get; init; } = true;

    public FogDetail Fog { get; init; } = FogDetail.Full;
    /// <summary>
    /// Factor for the distances at which terrain, plants and grass get simpler and disappear and characters move by fewer
    /// poses, from 0.25 to 4. More is finer.
    /// </summary>
    public float LodBias { get; init; } = 1;
    /// <summary>
    /// The most characters of a scene that take a new pose in one frame, from 1 to 10000. The others blend their last two
    /// until their turn; near ones wait less. Characters that come into view and those that always animate do not count.
    /// </summary>
    public int AnimationPoses { get; init; } = MaxAnimationPoses;
    /// <summary>
    /// The megabytes the textures may take, from 64 to 65536, which no tier exceeds; see <see cref="TextureStreaming.Budget"/>.
    /// Whatever the tier says, they take at most half the memory of the graphics card.
    /// </summary>
    public int TextureMemory { get; init; } = MaxTextureMemory;
    /// <summary>Samples for the soft shadows of 2D lights.</summary>
    public SoftShadowQuality Lights2D { get; init; } = SoftShadowQuality.High;

    internal const int MaxProbeFaces = 96;
    internal const int MaxAnimationPoses = 10000;
    internal const int MinTextureMemory = 64, MaxTextureMemory = 65536;

    /// <summary>Changes nothing.</summary>
    internal static QualityTier Authored { get; } = new("High");

    /// <summary>The tiers of a project that defines none, the cheapest first. High draws scenes as authored.</summary>
    public static IReadOnlyList<QualityTier> Standard { get; } =
    [
        new("Low")
        {
            ResolutionScale = 0.75f, ShadowResolution = 0.5f, ShadowDistance = 0.6f, PointShadows = 1, SpotShadows = 4, SoftShadows = SoftShadowQuality.Low,
            RayTracing = false, AmbientOcclusion = false, ScreenReflections = false, MirrorResolution = 0.5f, ReflectionProbeFaces = 1,
            LightShafts = false, DepthOfField = false, MotionBlur = false, Fog = FogDetail.Half, LodBias = 0.6f, AnimationPoses = 60, TextureMemory = 512, Lights2D = SoftShadowQuality.Low,
        },
        new("Medium")
        {
            ShadowDistance = 0.8f, PointShadows = 2, SpotShadows = 8, SoftShadows = SoftShadowQuality.Medium,
            RayTracing = false, MirrorResolution = 0.75f, LodBias = 0.8f, AnimationPoses = 200, TextureMemory = 1536, Lights2D = SoftShadowQuality.Medium,
        },
        Authored,
        new("Ultra") { ShadowResolution = 1.5f, LodBias = 1.5f },
    ];

    internal bool IsSame(QualityTier other) => Is(other.Name);
    internal bool Is(string name) => string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);

    /// <exception cref="ArgumentException">A value is out of its range.</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name)) throw new ArgumentException("A quality tier needs a name.");
        Check(ResolutionScale, MinResolutionScale, MaxResolutionScale, "resolutionScale");
        Check(ShadowResolution, 0.25f, 2, "shadowResolution");
        Check(ShadowDistance, 0, 4, "shadowDistance");
        Check(PointShadows, 0, LocalShadowMath.PointCapacity, "pointShadows");
        Check(SpotShadows, 0, LocalShadowMath.ConeCapacity, "spotShadows");
        Check(MirrorResolution, 0.125f, 1, "mirrorResolution");
        Check(ReflectionProbeFaces, 0, MaxProbeFaces, "reflectionProbeFaces");
        Check(LodBias, MinLodBias, MaxLodBias, "lodBias");
        Check(AnimationPoses, 1, MaxAnimationPoses, "animationPoses");
        Check(TextureMemory, MinTextureMemory, MaxTextureMemory, "textureMemory");
        if (!Enum.IsDefined(SoftShadows) || !Enum.IsDefined(Lights2D)) throw new ArgumentException($"{Name}: choose Low, Medium or High for softShadows and lights2D.");
        if (!Enum.IsDefined(Fog)) throw new ArgumentException($"{Name}: choose Half or Full for fog.");

        void Check(float value, float min, float max, string what)
        {
            if (!(value >= min && value <= max)) throw new ArgumentException(FormattableString.Invariant($"{Name}: {what} must be from {min} to {max}."));
        }
    }

    /// <exception cref="ArgumentException">There is no tier, two share a name, or a value is out of its range.</exception>
    internal static void Validate(IReadOnlyList<QualityTier> tiers)
    {
        if (tiers.Count == 0) throw new ArgumentException("A project needs at least one quality tier.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tier in tiers)
        {
            tier.Validate();
            if (!names.Add(tier.Name)) throw new ArgumentException($"Two quality tiers are named '{tier.Name}'.");
        }
    }

    // What the renderers read

    private static readonly RayTracingSettings NoRays = new();

    /// <summary>Whether the tier leaves every scene as it is.</summary>
    internal bool IsAuthored => Neutral.GetValue(this, static tier => new(tier with { Name = Authored.Name } == Authored)).Value;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<QualityTier, System.Runtime.CompilerServices.StrongBox<bool>> Neutral = new();

    /// <summary>The scene's settings within the tier's limits: the same object, or a copy that shares its parts.</summary>
    internal SceneRendering Limit(SceneRendering scene)
    {
        if (IsAuthored) return scene;
        var drawn = scene.Copy();
        drawn.Tier = this;
        if (!RayTracing) drawn.RayTracing = NoRays;
        drawn.ScreenSpace = scene.ScreenSpace.Limit(AmbientOcclusion, ScreenReflections);
        if (drawn.SoftShadowQuality > SoftShadows) drawn.SoftShadowQuality = SoftShadows;
        drawn.PointShadowBudget = Math.Min(drawn.PointShadowBudget, PointShadows);
        drawn.SpotShadowBudget = Math.Min(drawn.SpotShadowBudget, SpotShadows);
        drawn.PointShadowDistance *= ShadowDistance;
        drawn.SpotShadowDistance *= ShadowDistance;
        drawn.ReflectionProbeFaceBudget = Math.Min(drawn.ReflectionProbeFaceBudget, ReflectionProbeFaces);
        return drawn;
    }

    /// <summary>As <see cref="Limit(SceneRendering)"/>, for the post settings of one view.</summary>
    internal PostProcessSettings Limit(PostProcessSettings post) =>
        (DepthOfField || !post.DepthOfField) && (MotionBlur || !post.MotionBlur) && (Fxaa || !post.Fxaa) ? post
            : post with { DepthOfField = post.DepthOfField && DepthOfField, MotionBlur = post.MotionBlur && MotionBlur, Fxaa = post.Fxaa && Fxaa };

    /// <summary>The size to draw a window of <paramref name="width"/> by <paramref name="height"/> pixels at.</summary>
    internal (int Width, int Height) PictureSize(int width, int height) => ResolutionScale == 1 ? (width, height)
        : (Math.Max(1, (int)MathF.Round(width * ResolutionScale)), Math.Max(1, (int)MathF.Round(height * ResolutionScale)));

    /// <summary>Texels along a sun shadow map of <paramref name="full"/> texels, in steps of 64.</summary>
    internal int SunShadowSize(int full) => Math.Max(64, (int)MathF.Round(full * ShadowResolution / 64) * 64);

    /// <summary>Texels along the map of a point, spot or area light, which the shadow atlas keeps as a power of two.</summary>
    internal int LocalShadowSize(int full) => Math.Max(64, full >> Math.Max(0, (int)MathF.Round(-MathF.Log2(ShadowResolution))));

    /// <summary>Samples of a 2D light's soft shadow: the search for the blocker, then the penumbra.</summary>
    internal (uint Search, uint Penumbra) Light2DSamples => Lights2D switch
    {
        SoftShadowQuality.Low => (8, 8),
        SoftShadowQuality.Medium => (12, 16),
        _ => (16, 32),
    };
}

/// <summary>The quality part of the project settings: its tiers and the one a new player starts with on each platform.</summary>
public sealed record ProjectQuality
{
    /// <summary>The tiers, the cheapest first. Null has <see cref="QualityTier.Standard"/>.</summary>
    public IReadOnlyList<QualityTier>? Tiers { get; init; }
    /// <summary>The tier of a new player of the desktop export. Null follows the quality of the player options.</summary>
    public string? Desktop { get; init; }
    /// <summary>As <see cref="Desktop"/>, for the web export.</summary>
    public string? Web { get; init; }

    internal IReadOnlyList<QualityTier> AllTiers => Tiers ?? QualityTier.Standard;

    /// <summary>
    /// The tier that <paramref name="name"/> of <paramref name="before"/> became: the same, or the only new one when it is the
    /// only one gone. Null when it was removed.
    /// </summary>
    internal string? Renamed(string name, ProjectQuality before)
    {
        if (AllTiers.Any(tier => tier.Is(name))) return name;
        var gone = before.AllTiers.Where(tier => !AllTiers.Any(tier.IsSame)).ToArray();
        var added = AllTiers.Where(tier => !before.AllTiers.Any(tier.IsSame)).ToArray();
        return gone.Length == 1 && added.Length == 1 && gone[0].Is(name) ? added[0].Name : null;
    }

    /// <summary>The options of a new player with the tier of an export's platform.</summary>
    internal PlayerOptionSettings Over(PlayerOptionSettings options, bool web) =>
        (web ? Web : Desktop) is { } tier ? options with { Quality = tier } : options;

    /// <exception cref="ArgumentException">A tier is wrong, or a platform names one that does not exist.</exception>
    public void Validate()
    {
        QualityTier.Validate(AllTiers);
        foreach (var name in new[] { Desktop, Web })
            if (name is not null && !AllTiers.Any(tier => tier.Is(name)))
                throw new ArgumentException($"There is no quality tier '{name}'. The project has {string.Join(", ", AllTiers.Select(tier => tier.Name))}.");
    }
}
