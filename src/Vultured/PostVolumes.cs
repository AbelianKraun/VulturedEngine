using System.Numerics;

namespace Vultured;

/// <summary>
/// The runtime half of the Post volume component, from <c>App.GetPostVolume(node)</c>. It exists while the node has
/// <see cref="NodeComponents.PostVolume"/> settings and follows them and the node transform.
/// </summary>
public sealed class PostVolume
{
    private PostVolumeSettings? _checked;
    private bool _valid;

    internal PostVolume(Node node) => Node = node;

    public Node Node { get; }

    /// <summary>
    /// The component's settings on the node. Assign a changed copy, <c>volume.Settings = volume.Settings with { Weight = 0.5f }</c>,
    /// to change the volume; an override set to null stops overriding.
    /// </summary>
    public PostVolumeSettings Settings
    {
        get => Node.Components?.PostVolume ?? _checked ?? new();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            Node.Components = (Node.Components ?? new()) with { PostVolume = value };
        }
    }

    /// <summary>A caller-owned colour table that overrides the settings' <see cref="PostVolumeSettings.Lut"/> key while set.</summary>
    public Texture? LutTexture { get; set; }

    /// <summary>
    /// How much the volume counts for a camera at a world position: its weight inside the shape, falling linearly to 0
    /// over the blend distance outside it.
    /// </summary>
    public float WeightAt(Vector3 position)
    {
        if (Refresh() is not { } settings) return 0;
        if (settings.Shape == PostVolumeShape.Global) return settings.Weight;
        var distance = Distance(settings, position);
        if (distance <= 0) return settings.Weight;
        return distance < settings.BlendDistance ? settings.Weight * (1 - distance / settings.BlendDistance) : 0;
    }

    /// <summary>The settings, or null when they are not valid, which logs once.</summary>
    internal PostVolumeSettings? Refresh()
    {
        if (Node.Components?.PostVolume is not { } settings) return null;
        if (!ReferenceEquals(settings, _checked))
        {
            _checked = settings;
            try
            {
                settings.Validate();
                _valid = true;
            }
            catch (ArgumentException error)
            {
                _valid = false;
                Log.Write(LogLevel.Warning, $"Post volume on '{Node.Name}': {error.Message}", new(LogTopic.Game, Node));
            }
        }
        return _valid ? settings : null;
    }

    /// <summary>Metres from the shape, 0 inside. A node scaled to nothing has no inside.</summary>
    private float Distance(PostVolumeSettings settings, Vector3 position)
    {
        var world = Node.WorldMatrix;
        var offset = position - world.Translation;
        Vector3 x = new(world.M11, world.M12, world.M13), y = new(world.M21, world.M22, world.M23), z = new(world.M31, world.M32, world.M33);
        var scale = new Vector3(x.Length(), y.Length(), z.Length());
        if (!(MathF.Min(scale.X, MathF.Min(scale.Y, scale.Z)) > 1e-6f)) return float.PositiveInfinity;
        if (settings.Shape == PostVolumeShape.Sphere)
            return offset.Length() - settings.Radius * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z));
        var along = new Vector3(Vector3.Dot(offset, x), Vector3.Dot(offset, y), Vector3.Dot(offset, z)) / scale;
        return Vector3.Max(Vector3.Abs(along) - settings.Size * scale * 0.5f, Vector3.Zero).Length();
    }
}

/// <summary>
/// What a camera at one place draws with: the scene's settings after every Post volume there, from
/// <c>App.GetBlendedPost</c>. A copy for reading; it does not change the scene.
/// </summary>
public sealed record BlendedPost
{
    public float Exposure { get; internal set; }
    public float BloomStrength { get; internal set; }
    public float GodRayStrength { get; internal set; }
    public float LensFlareStrength { get; internal set; }
    public PostProcessSettings PostProcessing { get; internal set; } = new();
    /// <summary>Density of the scene's volumetric fog, 0 while it is off. Weather may add to it.</summary>
    public float FogDensity { get; internal set; }
    /// <summary>Tint of the light the fog scatters, linear RGB.</summary>
    public Vector3 FogColor { get; internal set; }

    /// <summary>The colour table <see cref="PostProcessing"/> names, or null without one.</summary>
    internal Texture? Lut { get; set; }
    internal VolumetricFogSettings Fog { get; set; } = new();
}

/// <summary>The visible Post volumes of the loaded scenes in blending order, and the blend a camera gets from them.</summary>
internal sealed class PostVolumes
{
    private readonly List<(PostVolume Volume, PostVolumeSettings Settings, Scene Scene)> _items = [];
    private Scene? _active;

    /// <summary>The player's options, which have the last word on every blend. Null for the authored look.</summary>
    internal PlayerOptions? Options { get; set; }

    /// <summary>Whether some volume can turn motion blur on, which needs last frame's transforms whoever draws.</summary>
    internal bool MayBlurMotion { get; private set; }

    /// <param name="scenes">The loaded scenes, the active one first.</param>
    internal PostVolumes Refresh(IReadOnlyList<Scene> scenes)
    {
        _items.Clear();
        MayBlurMotion = false;
        _active = scenes[0];
        foreach (var scene in scenes) Visit(scene.Root, scene);
        return this;
    }

    private void Visit(Node node, Scene scene)
    {
        if (!node.Visible) return;
        if (node.Runtime.PostVolume is { } volume && volume.Refresh() is { Weight: > 0 } settings)
        {
            var index = _items.Count;
            while (index > 0 && _items[index - 1].Settings.Priority > settings.Priority) index--;
            _items.Insert(index, (volume, settings, scene));
            MayBlurMotion |= settings.MotionBlur == true;
        }
        foreach (var child in node.Children) Visit(child, scene);
    }

    /// <summary>The settings for a camera at <paramref name="position"/>. Out of every volume they are the scene's own objects.</summary>
    internal BlendedPost Blend(SceneRendering scene, Vector3 position)
    {
        var fog = scene.Fog;
        var result = new BlendedPost
        {
            Exposure = scene.Exposure, BloomStrength = scene.BloomStrength, GodRayStrength = scene.GodRayStrength,
            LensFlareStrength = scene.LensFlareStrength, PostProcessing = scene.PostProcessing, Fog = fog,
            FogDensity = fog.Enabled ? fog.Density : 0, FogColor = fog.Albedo,
            Lut = Lut(scene.PostProcessing),
        };
        var copied = false;
        var foggy = false;
        foreach (var (volume, settings, owner) in _items)
        {
            var weight = volume.WeightAt(position);
            if (weight <= 0) continue;
            if (!copied) result.PostProcessing = scene.PostProcessing with { };
            copied = true;
            result.Exposure = Mix(result.Exposure, settings.Exposure, weight);
            result.BloomStrength = Mix(result.BloomStrength, settings.BloomStrength, weight);
            result.GodRayStrength = Mix(result.GodRayStrength, settings.GodRayStrength, weight);
            result.LensFlareStrength = Mix(result.LensFlareStrength, settings.LensFlareStrength, weight);
            result.FogDensity = Mix(result.FogDensity, settings.FogDensity, weight);
            result.FogColor = Mix(result.FogColor, settings.FogColor, weight);
            foggy |= settings.FogDensity is not null || settings.FogColor is not null;
            BlendLut(result, volume, settings, owner, weight);
            Apply(settings, weight, result.PostProcessing);
        }
        CheckLayout(result.Lut);
        if (foggy) result.Fog = fog.Blended(result.FogDensity, result.FogColor);
        Options?.Adjust(result);
        return result;
    }

    /// <summary>Moves every setting <paramref name="volume"/> overrides, except the colour table and its strength, towards it by <paramref name="weight"/>.</summary>
    internal static void Apply(PostVolumeSettings volume, float weight, PostProcessSettings post)
    {
        post.AutoExposure = Switch(post.AutoExposure, volume.AutoExposure, weight);
        post.Metering = Switch(post.Metering, volume.Metering, weight);
        post.ExposureCompensation = Mix(post.ExposureCompensation, volume.ExposureCompensation, weight);
        post.MinEv = Mix(post.MinEv, volume.MinEv, weight);
        post.MaxEv = Mix(post.MaxEv, volume.MaxEv, weight);
        post.AdaptationSpeedUp = Mix(post.AdaptationSpeedUp, volume.AdaptationSpeedUp, weight);
        post.AdaptationSpeedDown = Mix(post.AdaptationSpeedDown, volume.AdaptationSpeedDown, weight);
        post.ToneMapping = Switch(post.ToneMapping, volume.ToneMapping, weight);
        post.Contrast = Mix(post.Contrast, volume.Contrast, weight);
        post.Saturation = Mix(post.Saturation, volume.Saturation, weight);
        post.Temperature = Mix(post.Temperature, volume.Temperature, weight);
        post.Tint = Mix(post.Tint, volume.Tint, weight);
        post.Lift = Mix(post.Lift, volume.Lift, weight);
        post.Gamma = Mix(post.Gamma, volume.Gamma, weight);
        post.Gain = Mix(post.Gain, volume.Gain, weight);
        post.Vignette = Mix(post.Vignette, volume.Vignette, weight);
        post.FilmGrain = Mix(post.FilmGrain, volume.FilmGrain, weight);
        post.Fxaa = Switch(post.Fxaa, volume.Fxaa, weight);
        post.DepthOfField = Switch(post.DepthOfField, volume.DepthOfField, weight);
        post.Autofocus = Switch(post.Autofocus, volume.Autofocus, weight);
        post.FocusDistance = Mix(post.FocusDistance, volume.FocusDistance, weight);
        post.Aperture = Mix(post.Aperture, volume.Aperture, weight);
        post.FocalLength = Mix(post.FocalLength, volume.FocalLength, weight);
        post.MotionBlur = Switch(post.MotionBlur, volume.MotionBlur, weight);
        post.ShutterAngle = Mix(post.ShutterAngle, volume.ShutterAngle, weight);
        post.MotionBlurMaxRadius = Mix(post.MotionBlurMaxRadius, volume.MotionBlurMaxRadius, weight);
    }

    /// <summary>
    /// The picture has one colour table. From none, a volume's table fades in; from another, that one fades out over the
    /// first half of the weight and the volume's fades in over the second.
    /// </summary>
    private void BlendLut(BlendedPost result, PostVolume volume, PostVolumeSettings settings, Scene owner, float weight)
    {
        var post = result.PostProcessing;
        if (settings.Lut is null && volume.LutTexture is null)
        {
            post.LutStrength = Mix(post.LutStrength, settings.LutStrength, weight);
            return;
        }
        var next = volume.LutTexture is { IsDisposed: false } own ? own : Resolve(settings.Lut, owner);
        var strength = settings.LutStrength ?? 1;
        if (next is null) post.LutStrength *= 1 - weight;
        else if (result.Lut is null || ReferenceEquals(result.Lut, next))
            post.LutStrength = float.Lerp(result.Lut is null ? 0 : post.LutStrength, strength, weight);
        else if (weight < 0.5f)
        {
            post.LutStrength *= 1 - 2 * weight;
            return;
        }
        else post.LutStrength = strength * (2 * weight - 1);
        if (next is null) return;
        (result.Lut, post.LutTexture) = (next, next);
        post.Lut = volume.LutTexture is null ? settings.Lut : null;
    }

    /// <summary>The colour table of <paramref name="settings"/>: a script's texture, or the image its key names.</summary>
    internal Texture? Lut(PostProcessSettings settings) =>
        CheckLayout(settings.LutTexture is { IsDisposed: false } texture ? texture : Resolve(settings.Lut, _active));

    /// <summary>Textures already reported, for as long as they live.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Texture, object> Refused = [];

    /// <summary>The renderers draw without a table of another layout, which would otherwise look like a table that does nothing.</summary>
    private static Texture? CheckLayout(Texture? table)
    {
        if (table is not null && ColorLut.Size(table.Width, table.Height) == 0 && Refused.TryAdd(table, table))
            Log.Write(LogLevel.Warning, $"A color table of {table.Width}x{table.Height} pixels is ignored. {ColorLut.Layout}", new(LogTopic.Game));
        return table;
    }

    private static Texture? Resolve(string? key, Scene? scene) =>
        key is { Length: > 0 } && scene?.ResolveSceneTexture?.Invoke(key, false) is { IsDisposed: false } texture ? texture : null;

    private static float Mix(float from, float? to, float weight) => to is { } value ? float.Lerp(from, value, weight) : from;
    private static Vector3 Mix(Vector3 from, Vector3? to, float weight) => to is { } value ? Vector3.Lerp(from, value, weight) : from;
    private static T Switch<T>(T from, T? to, float weight) where T : struct => to is { } value && weight >= 0.5f ? value : from;
}
