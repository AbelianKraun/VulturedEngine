using System.Numerics;

namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>The section of the player's settings that holds what the player chose for cameras.</summary>
    private const string CameraSection = "vultured.camera";
    private float _shakeScale = 1;

    /// <summary>
    /// The scene's camera director: the live virtual camera, the blends between them and the size of shakes; the same as
    /// <see cref="Scene.Cameras"/>. An additive scene has its own, for its own main camera.
    /// </summary>
    public CameraDirector Cameras => _scene.Cameras;

    /// <summary>
    /// The Virtual camera component of <paramref name="node"/> at runtime, or null when it has none: priority, targets,
    /// orbit and dolly. Add or remove the component through <see cref="Node.Components"/>, or add a node with
    /// <see cref="Scene.CreateVirtualCamera"/>.
    /// </summary>
    public VirtualCamera? GetVirtualCamera(Node node) => node.Runtime.VirtualCamera;

    /// <summary>The Camera shake source component of <paramref name="node"/> at runtime, or null when it has none.</summary>
    public CameraShakeSource? GetShakeSource(Node node)
    {
        if (node.Runtime.CameraShakeSource is not { } source) return null;
        source.Shakes = Shakes;
        return source;
    }

    /// <summary>
    /// Shakes the camera wherever it is. Shakes add up to a trauma of at most 1, and the camera moves by its square: 0.3 is
    /// a tap, 0.6 a blow and 1 the most <see cref="CameraDirector.Settings"/> allows.
    /// </summary>
    /// <param name="strength">The trauma it adds, which fades to nothing over <paramref name="seconds"/> of game time.</param>
    public CameraShake Shake(float strength, float seconds = 0.5f) => Shakes.Add(null, strength, 0, 0, seconds);

    /// <summary>Shakes the cameras around a point, such as an explosion: in full there, and fading to nothing at <paramref name="radius"/> metres.</summary>
    public CameraShake Shake(Vector3 position, float strength, float radius, float seconds = 0.5f) => Shakes.Add(position, strength, 0, radius, seconds);

    /// <summary>
    /// The player's own setting for camera shake, from 0 (off, for players it makes ill) to 1. It is kept with
    /// <see cref="Settings"/> and holds for every scene of the game.
    /// </summary>
    public float ShakeScale
    {
        get => SaveStore?.Settings is not { } settings ? _shakeScale
            : settings.Has(CameraSection) ? Math.Clamp(settings.Section(CameraSection).Get("shake", 1f), 0, 1) : 1;
        set
        {
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "The shake scale must be within 0 and 1.");
            _shakeScale = Math.Clamp(value, 0, 1);
            SaveStore?.Settings.Section(CameraSection).Set("shake", _shakeScale);
        }
    }

    /// <summary>The shakes of the session, shared by its scenes.</summary>
    internal CameraShakes Shakes { get; init; } = new();

    /// <summary>What the host's physics can tell a third-person camera about the walls around it.</summary>
    internal CameraClearance? Clearance { get; init; }

#if VULTURED_BROWSER
    private Vector2 PictureSize => ViewportSize;
#else
    private Vector2 PictureSize => _application?.Canvas.Size ?? new(16, 9);
#endif

    /// <summary>Moves the main camera to this frame's shot. Runs after the scripts' LateUpdate.</summary>
    internal void UpdateCameras(Time time)
    {
        // Reading the player's setting costs a look-up in the settings, so only a frame that shakes does.
        _scene.Cameras.Update(_scene, time, PictureSize, Clearance, Shakes, Shakes.Count > 0 ? ShakeScale : 1);
    }
}
