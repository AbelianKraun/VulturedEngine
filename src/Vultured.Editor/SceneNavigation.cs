using System.Numerics;

namespace Vultured.Editor;

/// <summary>
/// Scene View camera moves as in Unity, around a pivot: the point the view looks at, which framing sets and panning carries
/// along. Each move keeps the camera looking at the pivot.
/// </summary>
internal static class SceneNavigation
{
    /// <summary>Radians the view turns per pixel of an Alt+left drag.</summary>
    public const float OrbitPerPixel = 0.005f;
    /// <summary>Each wheel notch keeps this fraction of the distance to the pivot.</summary>
    public const float ZoomPerNotch = 0.85f;
    /// <summary>Wheel notches per pixel of an Alt+right drag.</summary>
    public const float ZoomNotchesPerPixel = 0.02f;
    public const float MinimumDistance = 0.05f;

    /// <summary>
    /// Gives the view clip planes of its own, so that what it frames or zooms out from does not fall behind the far plane of
    /// the game. They follow the distance to the pivot, or what an orthographic view shows of the scene, and reach at least as far as <paramref name="game"/>.
    /// </summary>
    public static void FitClipPlanes(Camera camera, Vector3 pivot, Camera game)
    {
        var reach = Vector3.Distance(camera.Position, pivot);
        if (camera.Projection == ProjectionMode.Orthographic) reach = MathF.Max(reach, camera.OrthographicSize);
        camera.Near = MathF.Min(0.1f, game.Near);
        camera.Far = MathF.Max(MathF.Max(1000, game.Far), 4 * reach);
    }

    /// <summary>Turns the view around <paramref name="pivot"/>, keeping its distance; a drag to the right turns the view right.</summary>
    public static void Orbit(Camera camera, Vector3 pivot, Vector2 pixels)
    {
        var distance = Vector3.Distance(camera.Position, pivot);
        if (camera.ViewBasis is not null)
        {
            // Leave an axis view from the direction it shows.
            var forward = camera.Forward;
            camera.ViewBasis = null;
            camera.Yaw = MathF.Atan2(forward.X, -forward.Z);
            camera.Pitch = MathF.Asin(Math.Clamp(forward.Y, -1, 1));
        }
        camera.Yaw += pixels.X * OrbitPerPixel;
        camera.Pitch -= pixels.Y * OrbitPerPixel;
        camera.Position = pivot - camera.Forward * distance;
    }

    /// <summary>
    /// The world offset that keeps the point at the pivot's depth under the cursor when the cursor moves by
    /// <paramref name="pixels"/> in a view <paramref name="viewHeight"/> pixels tall. Add it to the camera and the pivot.
    /// </summary>
    public static Vector3 PanOffset(Camera camera, Vector3 pivot, Vector2 pixels, float viewHeight)
    {
        var depth = MathF.Max(camera.Near, Vector3.Dot(pivot - camera.Position, camera.Forward));
        var perPixel = camera.FrustumHeightAt(depth) / MathF.Max(1, viewHeight);
        return (-pixels.X * camera.Right + pixels.Y * camera.Up) * perPixel;
    }

    /// <summary>
    /// Moves toward the pivot by <paramref name="notches"/> (positive zooms in), never past <see cref="MinimumDistance"/>; an
    /// orthographic view shrinks its height instead.
    /// </summary>
    public static void Zoom(Camera camera, Vector3 pivot, float notches)
    {
        var factor = MathF.Pow(ZoomPerNotch, notches);
        if (camera.Projection == ProjectionMode.Orthographic)
        {
            camera.OrthographicSize = Math.Clamp(camera.OrthographicSize * factor, 0.01f, 100000);
            return;
        }
        var distance = Vector3.Distance(camera.Position, pivot);
        var next = MathF.Max(MinimumDistance, distance * factor);
        camera.Position = pivot - camera.Forward * next;
    }

    /// <summary>
    /// Points the view, keeping its direction, at the centre of <paramref name="bounds"/> from the distance where the
    /// bounding sphere, grown by half for a margin, fills the narrower side of a <paramref name="viewSize"/> view. Returns the new pivot.
    /// </summary>
    public static Vector3 Frame(Camera camera, Aabb bounds, Vector2 viewSize)
    {
        var center = bounds.Center;
        var radius = MathF.Max(bounds.Size.Length() * 0.75f, 0.5f);
        var aspect = viewSize.Y > 0 ? viewSize.X / viewSize.Y : 1;
        var halfVertical = camera.FieldOfView * 0.5f;
        var halfHorizontal = MathF.Atan(MathF.Tan(halfVertical) * aspect);
        var distance = radius / MathF.Sin(MathF.Min(halfVertical, halfHorizontal));
        camera.OrthographicSize = radius / MathF.Min(1, aspect);
        camera.Position = center - camera.Forward * MathF.Max(distance, camera.Near * 2);
        return center;
    }

    /// <summary>
    /// The world direction arrow keys move the view in: up and down go along the view's heading on the ground, left and
    /// right strafe. Looking straight down, up moves toward the top of the screen.
    /// </summary>
    public static Vector3 PlaneDirection(Camera camera, Vector2 input)
    {
        var ahead = new Vector3(camera.Forward.X, 0, camera.Forward.Z);
        if (ahead.LengthSquared() < 1e-4f) ahead = new Vector3(camera.Up.X, 0, camera.Up.Z);
        if (ahead.LengthSquared() < 1e-8f || input == Vector2.Zero) return Vector3.Zero;
        ahead = Vector3.Normalize(ahead);
        var right = Vector3.Cross(ahead, Vector3.UnitY);
        var direction = ahead * input.Y + right * input.X;
        return direction.LengthSquared() > 1 ? Vector3.Normalize(direction) : direction;
    }
}
