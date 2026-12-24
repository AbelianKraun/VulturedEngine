namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>
    /// What things are made of: the <see cref="SurfaceType"/>s of the scene, footsteps and hits to play, and events for what
    /// the scene played. <see cref="Scene.SurfaceEffects"/> has the settings.
    /// </summary>
    public SurfaceEffects Surfaces => field ??= new(_scene, this) { Types = SharedSurfaces ?? new(), Probe = SurfaceProbe };

    /// <summary>The registry of a player whose scenes share one physics.</summary>
    internal SurfaceTypes? SharedSurfaces { get; init; }
    internal Func<System.Numerics.Vector3, float, Node, SurfaceHit?>? SurfaceProbe { get; init; }
}
