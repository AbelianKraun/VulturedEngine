using System.Numerics;

namespace Vultured;

/// <summary>
/// The runtime half of the Camera 2D component. It moves the camera's node after every script's LateUpdate. The snap to the
/// pixel grid and the shake only move the picture: the node keeps the position the camera follows with.
/// </summary>
public sealed class Camera2D
{
    private readonly Node _node;
    private readonly Camera _camera;
    private Node? _target, _followed;
    private bool _following;
    private Vector2 _lastFocus, _ahead, _velocity;
    private float _shake, _shakeSeconds, _shakeDuration, _shakeFrequency, _shakeTime;
    private Vector2 _shakeOffset;
    private Camera? _small;

    internal Camera2D(Node node) => (_node, _camera) = (node, new Camera(node));

    /// <summary>The component's settings. Assigning them is the same as replacing <see cref="NodeComponents.Camera2D"/>.</summary>
    public Camera2DSettings Settings
    {
        get => _node.Components?.Camera2D ?? throw new InvalidOperationException($"Node '{_node.Name}' has no Camera 2D component.");
        set => _node.Components = (_node.Components ?? new()) with { Camera2D = value ?? throw new ArgumentNullException(nameof(value)) };
    }

    /// <summary>
    /// The node the camera follows, or null without one in the scene. Assigning it keeps the camera where it is, to move
    /// over smoothly; <see cref="Cut"/> jumps.
    /// </summary>
    public Node? Target
    {
        get
        {
            if (!Guid.TryParse(Settings.TargetNode, out var id)) return _target = null;
            var root = Root(_node);
            return _target?.Id == id && Root(_target) == root ? _target : _target = Descendant(root, id);

            static Node Root(Node node)
            {
                while (node.Parent is { } parent) node = parent;
                return node;
            }
        }
        set
        {
            _target = value;
            Settings = Settings with { TargetNode = value?.Id.ToString() };
        }
    }

    /// <summary>The centre of the view in the world's XY plane, before the snap to pixels and the shake.</summary>
    public Vector2 Position
    {
        get => new(_node.WorldMatrix.M41, _node.WorldMatrix.M42);
        set
        {
            var position = _node.WorldMatrix.Translation;
            if (position.X != value.X || position.Y != value.Y) _camera.Position = new(value, position.Z);
        }
    }

    /// <summary>Screen pixels per art pixel while <see cref="Camera2DSettings.PixelPerfect"/> is on, or 0.</summary>
    public int PixelScale => Layout?.Scale ?? 0;

    /// <summary>
    /// Moves the picture by this many world units, on top of <see cref="Shake"/>. Assign it every frame to drive a shake of
    /// your own; it stays until it is assigned again.
    /// </summary>
    public Vector2 ShakeOffset { get; set; }

    /// <summary>
    /// Shakes this camera's picture by up to <paramref name="amplitude"/> world units, fading out over <paramref name="seconds"/>. A new
    /// shake replaces one that has less left. The picture never turns, so pixel art stays on its grid;
    /// <see cref="AppServices.Shake(float, float)"/> shakes any camera, and turns it too.
    /// </summary>
    /// <param name="frequency">Changes of direction per second, about.</param>
    public void Shake(float amplitude, float seconds, float frequency = 20)
    {
        if (!(amplitude >= 0) || !float.IsFinite(amplitude)) throw new ArgumentOutOfRangeException(nameof(amplitude));
        if (!(seconds > 0) || !float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (!(frequency > 0) || !float.IsFinite(frequency)) throw new ArgumentOutOfRangeException(nameof(frequency));
        if (amplitude < Strength) return;
        (_shake, _shakeSeconds, _shakeDuration, _shakeFrequency, _shakeTime) = (amplitude, seconds, seconds, frequency, 0);
    }

    /// <summary>Puts the camera on its target at the end of the frame without smoothing, such as after a teleport.</summary>
    public void Cut() => _following = false;

    private float Strength => _shakeSeconds > 0 ? _shake * _shakeSeconds / _shakeDuration : 0;

    /// <summary>How the screen's pixels map to the art's, or null without a pixel-perfect picture.</summary>
    internal PixelLayout? Layout { get; private set; }

    /// <summary>From the node to the centre of the picture: the shake and the snap to the pixel grid.</summary>
    internal Vector3 ViewOffset { get; private set; }

    /// <summary>
    /// Follows the target and keeps to the level, for a view of <paramref name="screen"/> pixels. It moves the node, and
    /// <see cref="Frame"/> then lays the picture out.
    /// </summary>
    /// <param name="held">
    /// Whether a virtual camera moves the node. This one then only shakes and fits its pixels, and goes back to its target
    /// smoothly from where the director leaves it.
    /// </param>
    internal void Follow(float seconds, Vector2 screen, bool held = false)
    {
        if (_node.Components?.Camera2D is not { Enabled: true } settings)
            return;
        Fit(settings, screen);
        if (held) (_followed, _ahead, _velocity) = (null, default, default);
        else
        {
            var target = Target;
            var position = target is null ? Position : Step(settings, target, seconds);
            if (settings.Confine) position = Confine(position, settings.BoundsMin, settings.BoundsMax, HalfView(screen, target));
            Position = position;
        }
        _following = true;

        if (_shakeSeconds > 0)
        {
            _shakeTime += seconds;
            _shakeSeconds = MathF.Max(0, _shakeSeconds - seconds);
        }
        var strength = Strength;
        _shakeOffset = strength > 0 ? new Vector2(Noise(_shakeTime * _shakeFrequency, 0), Noise(_shakeTime * _shakeFrequency, 1)) * strength : default;
    }

    /// <summary>Lays the picture out around where the node is now: the pixel grid and the shake. It takes no time, so an editor can show it too.</summary>
    internal void Frame(Vector2 screen)
    {
        if (_node.Components?.Camera2D is not { Enabled: true } settings)
        {
            (Layout, ViewOffset) = (null, default);
            return;
        }
        Fit(settings, screen);
        var (position, shake) = (Position, _shakeOffset + ShakeOffset);
        var shown = position + shake;
        if (Layout is { } layout)
        {
            var pixel = 1 / settings.PixelsPerUnit;
            shown = new Vector2(MathF.Round(shown.X * settings.PixelsPerUnit), MathF.Round(shown.Y * settings.PixelsPerUnit)) * pixel;
            if (settings.Confine && shake == default)
            {
                // Rounding may cross the edge of the level by less than a pixel: step back inside.
                var half = HalfView(screen, Target);
                shown.X = Inside(shown.X, position.X, settings.BoundsMin.X + half.X, settings.BoundsMax.X - half.X, pixel);
                shown.Y = Inside(shown.Y, position.Y, settings.BoundsMin.Y + half.Y, settings.BoundsMax.Y - half.Y, pixel);
            }
            // An odd side has its centre in the middle of a screen pixel, where the edges of art pixels must not fall.
            if (!layout.Upscale) shown += new Vector2((int)screen.X & 1, -((int)screen.Y & 1)) * (pixel / layout.Scale / 2);
        }
        ViewOffset = new(shown - position, 0);
    }

    private void Fit(Camera2DSettings settings, Vector2 screen) =>
        Layout = settings.PixelPerfect && _camera.Projection == ProjectionMode.Orthographic ? PixelLayout.Fit(settings, screen) : null;

    /// <summary>
    /// The camera that draws the small picture an upscaling view enlarges, or null when <paramref name="view"/> draws at the
    /// size of its output. It is the same object every frame, which the history of temporal effects depends on.
    /// </summary>
    internal Camera? Small(Camera view)
    {
        if (Layout is not { Upscale: true } layout) return null;
        var small = _small ??= new Camera();
        small.Projection = ProjectionMode.Orthographic;
        small.OrthographicSize = layout.Height / (2 * layout.PixelsPerUnit);
        (small.Near, small.Far) = (view.Near, view.Far);
        small.Position = view.Eye;
        small.ViewBasis = (view.Forward, view.Up);
        (small.PixelGrid, small.IgnoresParallax) = (layout.PixelsPerUnit, view.IgnoresParallax);
        return small;
    }

    private static float Inside(float value, float from, float min, float max, float pixel)
    {
        const float tolerance = 1e-4f;
        // A level smaller than the view, or a virtual camera that looks out of it.
        if (max < min || from < min - tolerance || from > max + tolerance) return value;
        return value > max + tolerance ? value - pixel : value < min - tolerance ? value + pixel : value;
    }

    private Vector2 Step(Camera2DSettings settings, Node target, float seconds)
    {
        var world = target.WorldMatrix;
        var focus = new Vector2(world.M41, world.M42) + settings.Offset;
        if (!_following)
        {
            (_followed, _lastFocus, _ahead, _velocity) = (target, focus, default, default);
            return focus;
        }
        // The way from one target to the next is not the speed of either.
        if (target != _followed) (_followed, _lastFocus) = (target, focus);
        if (!(seconds > 0)) return Position;
        var ahead = Vector2.Clamp((focus - _lastFocus) / seconds * settings.LookAhead, new(-settings.LookAheadLimit), new(settings.LookAheadLimit));
        _lastFocus = focus;
        _ahead = settings.LookAheadSmoothing > 0 ? Vector2.Lerp(ahead, _ahead, MathF.Exp(-3 * seconds / settings.LookAheadSmoothing)) : ahead;

        var from = Position;
        var away = focus + _ahead - from;
        var zone = settings.DeadZone / 2;
        var goal = from + new Vector2(Beyond(away.X, zone.X), Beyond(away.Y, zone.Y));
        if (!(settings.Smoothing > 0)) return goal;
        // A critically damped spring, solved exactly for the step, so the frame rate does not change the motion.
        var rate = 2 / settings.Smoothing;
        var decay = MathF.Exp(-rate * seconds);
        var distance = from - goal;
        var pull = _velocity + rate * distance;
        _velocity = (_velocity - rate * seconds * pull) * decay;
        return goal + (distance + pull * seconds) * decay;

        static float Beyond(float distance, float zone) => MathF.Abs(distance) <= zone ? 0 : distance - MathF.CopySign(zone, distance);
    }

    private Vector2 HalfView(Vector2 screen, Node? target)
    {
        var plane = target?.WorldMatrix.M43 ?? 0;
        var height = Layout?.OrthographicSize ?? _camera.FrustumHeightAt(MathF.Abs(_node.WorldMatrix.M43 - plane)) / 2;
        return new(height * (screen.Y > 0 ? screen.X / screen.Y : 1), height);
    }

    private Vector2 Confine(Vector2 position, Vector2 min, Vector2 max, Vector2 half)
    {
        var confined = new Vector2(Axis(position.X, min.X, max.X, half.X), Axis(position.Y, min.Y, max.Y, half.Y));
        // The edge stops the camera: the speed towards it must not carry over to the way back.
        if (confined.X != position.X) _velocity.X = 0;
        if (confined.Y != position.Y) _velocity.Y = 0;
        return confined;

        static float Axis(float value, float min, float max, float half) =>
            max - min <= 2 * half ? (min + max) / 2 : Math.Clamp(value, min + half, max - half);
    }

    /// <summary>Smooth noise from -1 to 1 that passes through a new random value at every whole <paramref name="time"/>. The same each run.</summary>
    private static float Noise(float time, uint axis)
    {
        var step = MathF.Floor(time);
        var part = time - step;
        return float.Lerp(Value((uint)step, axis), Value((uint)step + 1, axis), part * part * (3 - 2 * part));

        static float Value(uint step, uint axis)
        {
            var hash = (step * 2 + axis + 1) * 0x9E3779B1u;
            hash = (hash ^ hash >> 15) * 0x85EBCA77u;
            hash = (hash ^ hash >> 13) * 0xC2B2AE3Du;
            return (hash ^ hash >> 16) / (float)uint.MaxValue * 2 - 1;
        }
    }

    private static Node? Descendant(Node node, Guid id)
    {
        if (node.Id == id) return node;
        foreach (var child in node.Children)
            if (Descendant(child, id) is { } found) return found;
        return null;
    }
}
