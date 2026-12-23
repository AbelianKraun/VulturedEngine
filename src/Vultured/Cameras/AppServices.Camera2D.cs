using System.Numerics;

namespace Vultured;

public sealed partial class AppServices
{
    private readonly List<(Camera2D Camera, Vector2 Screen)> _flatCameras = [];

    /// <summary>
    /// The Camera 2D of <paramref name="node"/>, or null when it has none: what it follows, its limits, the pixel scale and
    /// the shake. Add one by assigning <see cref="NodeComponents.Camera2D"/> beside a Camera.
    /// </summary>
    public Camera2D? GetCamera2D(Node node) => node.Runtime.Camera2D;

    /// <summary>Moves the 2D cameras after their targets, once the scripts' LateUpdate has run and before the director shows a virtual camera or shakes. While one is live, the main camera's follows nothing.</summary>
    internal void FollowCameras2D(float seconds)
    {
        _flatCameras.Clear();
        Collect(_scene.Root);
        var held = _scene.Cameras.Live is null ? null : _scene.MainCamera.Node?.Runtime.Camera2D;
        foreach (var (camera, screen) in _flatCameras) camera.Follow(seconds, screen, camera == held);

        void Collect(Node node)
        {
            if (node.Runtime.Camera2D is { } camera) _flatCameras.Add((camera, ScreenOf(node)));
            foreach (var child in node.Children) Collect(child);
        }
    }

    /// <summary>Lays out the pictures of the cameras <see cref="FollowCameras2D"/> moved, once nothing moves their nodes any more.</summary>
    internal void FrameCameras2D()
    {
        foreach (var (camera, screen) in _flatCameras) camera.Frame(screen);
    }

    /// <summary>The pixels the camera of <paramref name="node"/> draws into: its texture's, or its part of the window's.</summary>
    private Vector2 ScreenOf(Node node)
    {
        if (node.Components?.Camera is not { } camera) return Window.Size;
        var size = !camera.Main && camera.OutputWidth > 0 ? new(camera.OutputWidth, camera.OutputHeight) : Window.Size;
        var (_, _, width, height) = new ViewportRect(camera.Viewport.X, camera.Viewport.Y, camera.Viewport.Z, camera.Viewport.W).PixelArea((int)size.X, (int)size.Y);
        return new(width, height);
    }
}
