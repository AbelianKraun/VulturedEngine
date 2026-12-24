using System.Numerics;

namespace Vultured;

public sealed partial class AppServices
{
    // Nothing stands on it, so a probe on its behalf leaves nobody out.
    private static readonly Node Prober = new("Ground marks");

    private GroundMarkWalkers? _groundWalkers;

    /// <summary>Gives the scene's ground marks the terrain, surfaces and colliders of the running scene.</summary>
    /// <param name="covered">Whether something above a point keeps the snow off it.</param>
    internal void AttachGroundMarks(Func<Vector3, bool>? covered) => _scene.GroundMarks.Host = new()
    {
        Terrain = FindGround,
        Surfaces = Surfaces.Types,
        Probe = SurfaceProbe is null ? null : (origin, distance) => SurfaceProbe(origin, distance, Prober),
        Covered = covered,
    };

    /// <summary>Prints the steps a character made since the last frame.</summary>
    /// <param name="walker">What identifies the character from frame to frame.</param>
    internal void WalkGroundMarks(object walker, Node? node, Vector3 feet, bool grounded)
    {
        if (!_scene.GroundMarks.TakesCharacters) return;
        (_groundWalkers ??= new(_scene.GroundMarks, this)).Follow(walker, node, feet, grounded);
    }

    /// <summary>The ground a foot comes down on, past the walker's own colliders, which a ray from inside them does not meet.</summary>
    internal SurfaceHit? ProbeGroundMark(Vector3 origin, float distance) => SurfaceProbe?.Invoke(origin, distance, Prober);

    internal void EndGroundWalks() => _groundWalkers?.EndFrame();
}
