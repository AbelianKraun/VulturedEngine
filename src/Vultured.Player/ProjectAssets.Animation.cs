namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    /// <summary>
    /// Replaces the markers of one clip of a model in its import settings. Reimporting the model keeps them, by clip name.
    /// </summary>
    public AnimationMarker[] SetAnimationEvents(string key, string clip, IEnumerable<AnimationMarker> markers)
    {
        if (!IsModel(key)) throw new ArgumentException($"'{key}' is not a model.");
        var data = Read(key).Animations.FirstOrDefault(item => item.Name == clip)
            ?? throw new ArgumentException($"Model '{key}' has no clip '{clip}'.");
        var ordered = markers.OrderBy(marker => marker.Time).ToArray();
        foreach (var marker in ordered)
        {
            if (string.IsNullOrWhiteSpace(marker.Name)) throw new ArgumentException("An animation event needs a name.");
            if (!(marker.Time >= 0 && marker.Time <= data.Duration))
                throw new ArgumentException($"Event '{marker.Name}' is outside clip '{clip}', which lasts {data.Duration:0.###} s.");
        }
        var settings = ImportSettings(key);
        var events = new Dictionary<string, AnimationMarker[]>(settings.Events ?? []);
        if (ordered.Length > 0) events[clip] = ordered;
        else events.Remove(clip);
        SetImportSettings(key, settings with { Events = events.Count > 0 ? events : null });
        return ordered;
    }

    /// <summary>The imported model with the events its import settings name. A clip that got shorter keeps its late events at its end.</summary>
    private static NativeAsset WithEvents(NativeAsset asset, AssetImportSettings settings)
    {
        if (settings.Events is not { Count: > 0 } events || asset is not ModelAsset { Model: var model }) return asset;
        return new ModelAsset(model with
        {
            Animations = [.. model.Animations.Select(clip => !events.TryGetValue(clip.Name, out var markers) ? clip
                : new AnimationClip(clip.Name, clip.Channels)
                    { Loop = clip.Loop, Events = [.. markers.Select(marker => marker with { Time = Math.Clamp(marker.Time, 0, clip.Duration) })] })],
        });
    }
}
