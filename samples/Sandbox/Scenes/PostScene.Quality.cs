using Silk.NET.Input;
using Vultured;

/// <summary>
/// Quality tiers from script. U steps through the tiers of the game with a cheaper one of its own in front, and I turns on
/// the automatic mode, which lowers the resolution and then the tier when frames take longer than the target allows. Every
/// change is logged with its reason. The scene's settings stay as they are, so leaving the scene leaves nothing behind.
/// </summary>
internal sealed class QualityDemo : KeyScript
{
    private IReadOnlyList<QualityTier> _before = [];
    private string _chosen = "";

    public string Status => $"{App.Quality.Active.Name} at {App.Quality.ResolutionScale * 100:0} %{(App.Quality.Automatic ? $", holding {App.Quality.TargetFrameRate} fps" : "")}";

    public override void Start()
    {
        (_before, _chosen) = (App.Quality.Tiers, App.Options.Quality);
        App.Quality.Tiers = [new("Minimal") { ResolutionScale = 0.5f, ShadowResolution = 0.25f, DepthOfField = false, MotionBlur = false, Bloom = false, LightShafts = false }, .. _before];
        App.Quality.Changed += change => Log.Info(FormattableString.Invariant(
            $"Quality demo: {change.Tier} at {change.ResolutionScale * 100:0} % ({(change.Automatic ? "automatic, " : "")}{change.Reason})."));
    }

    public override void Update(Time time)
    {
        var quality = App.Quality;
        if (Pressed(Key.U)) quality.Set(quality.Tiers[(quality.Tiers.ToList().IndexOf(quality.Chosen) + 1) % quality.Tiers.Count].Name);
        if (Pressed(Key.I)) quality.Automatic = !quality.Automatic;
    }

    public override void Stop()
    {
        App.Quality.Automatic = false;
        App.Quality.Tiers = _before;
        App.Quality.Set(_chosen);
    }
}
