using System.Numerics;
using Vultured.Animation;

namespace Vultured;

/// <summary>
/// Shows the scene's virtual cameras through its main camera: <see cref="Scene.Cameras"/>, or <c>App.Cameras</c>. After the
/// scripts' LateUpdate it picks the live one by priority, blends when that changes, adds the shake and moves the main
/// camera. While a virtual camera is live nothing else moves the main camera; without one its Camera 2D or the scripts do,
/// and shakes still reach it.
/// </summary>
public sealed class CameraDirector
{
    private sealed class Transition
    {
        /// <summary>The camera it leaves, still running, or null when it starts from <see cref="Start"/>.</summary>
        public VirtualCamera? From { get; set; }
        public CameraPose Start { get; set; }
        public float StartGain { get; set; }
        public float Seconds { get; init; }
        public EaseType Ease { get; init; }
        public float Elapsed { get; set; }
        public float Weight => Easing.Evaluate(Ease, Elapsed / Seconds);
    }

    /// <summary>What a camera is moved by: its node's transform, or its own position and angles without one.</summary>
    private readonly record struct Stand(Vector3 Position, Quaternion Rotation, float Yaw, float Pitch)
    {
        public static Stand Of(Camera camera) => camera.Node is { Transform: var transform }
            ? new(transform.Position, transform.Rotation, 0, 0) : new(camera.Position, default, camera.Yaw, camera.Pitch);
    }

    private CameraDirectorSettings _settings = new();
    private Transition? _blend;
    private (float? Seconds, EaseType? Ease)? _next;
    private VirtualCamera? _pinned;
    private CameraPose _pose;
    private float _gain = 1;
    private (Camera Camera, Stand Steady, Stand Shaken)? _shaken;
    private (Camera Camera, Stand Steady, Stand Shown, CameraPose Lens, (Vector3, Vector3)? Basis, Node? Hidden)? _photo;
    private long _frame;

    /// <summary>The Photo mode component of the scene, found while looking for cameras.</summary>
    internal PhotoModeSettings? PhotoMode { get; private set; }

    /// <summary>The visible nodes with a Dialogue, Subtitles or Cutscene component, found in the same pass.</summary>
    internal List<Node> StoryNodes { get; } = [];

    /// <summary>The camera that <see cref="BlendTo"/> holds, or null.</summary>
    internal VirtualCamera? Pinned => _pinned;

    /// <summary>Blends and the size of shakes. The scene file keeps them.</summary>
    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public CameraDirectorSettings Settings
    {
        get => _settings;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            _settings = value;
        }
    }

    /// <summary>The virtual camera shown, or blended to, since the last frame; null when there is none.</summary>
    public VirtualCamera? Live { get; private set; }

    public bool IsBlending => _blend is not null;

    /// <summary>The share of the blend's time gone, from 0 to 1. It is 1 when nothing blends.</summary>
    public float BlendProgress => _blend is { } blend ? Math.Clamp(blend.Elapsed / blend.Seconds, 0, 1) : 1;

    /// <summary>How hard the last frame shook at the camera, from 0 to 1, before the player's setting.</summary>
    public float Trauma { get; private set; }

    /// <summary>
    /// Shows a virtual camera whatever the priorities, until <see cref="Release"/>, another BlendTo, or the camera is
    /// disabled, hidden or removed.
    /// </summary>
    /// <param name="camera">A node with a Virtual camera component.</param>
    /// <param name="seconds">Zero cuts. Null takes the time from <see cref="Settings"/>.</param>
    /// <param name="ease">Null takes the curve from <see cref="Settings"/>.</param>
    public void BlendTo(Node camera, float? seconds = null, EaseType? ease = null)
    {
        ArgumentNullException.ThrowIfNull(camera);
        var next = camera.Runtime.VirtualCamera ?? throw new ArgumentException($"Node '{camera.Name}' has no Virtual camera component.", nameof(camera));
        SetNext(seconds, ease);
        _pinned = next;
    }

    /// <summary>Returns to the camera with the highest priority after <see cref="BlendTo"/>.</summary>
    public void Release(float? seconds = null, EaseType? ease = null)
    {
        SetNext(seconds, ease);
        _pinned = null;
    }

    /// <summary>Sets how long the change between two cameras takes; null stands for any camera. Zero seconds cut.</summary>
    public void SetBlend(Node? from, Node? to, float seconds, EaseType ease = EaseType.SineInOut)
    {
        var (leaves, goes) = (from?.Id.ToString(), to?.Id.ToString());
        Settings = Settings with
        {
            Blends = [.. Settings.Blends.Where(blend => blend.FromNode != leaves || blend.ToNode != goes),
                new() { FromNode = leaves, ToNode = goes, Seconds = seconds, Ease = ease }],
        };
    }

    private void SetNext(float? seconds, EaseType? ease)
    {
        if (seconds is { } time && !(time >= 0 && float.IsFinite(time))) throw new ArgumentOutOfRangeException(nameof(seconds), time, "A blend time must be zero or positive.");
        if (ease is { } curve && !Enum.IsDefined(curve)) throw new ArgumentOutOfRangeException(nameof(ease));
        _next = (seconds, ease);
    }

    internal void Update(Scene scene, Time time, Vector2 picture, CameraClearance? clearance, CameraShakes shakes, float shakeScale)
    {
        Restore();
        var first = _frame++ == 0;
        var main = scene.MainCamera;
        var aspect = main.AspectRatio(picture);
        VirtualCamera? best = null;
        PhotoMode = null;
        StoryNodes.Clear();
        Look(scene.Root);

        if (_pinned is { } pinned && !Usable(pinned)) _pinned = null;
        var chosen = _pinned ?? best;
        if (chosen != Live) Change(chosen, first, main);
        _next = null;

        if (Live is { } live)
        {
            _pose = Shoot(live);
            _gain = live.Current.ShakeGain;
            if (_blend is { } blend)
            {
                blend.Elapsed += time.CameraDelta;
                if (blend.Elapsed >= blend.Seconds) _blend = null;
                else
                {
                    if (blend.From is { } from)
                    {
                        // A camera that was destroyed meanwhile leaves its last picture.
                        if (from.Refresh() && VirtualCamera.Root(from.Node) == scene.Root) Shoot(from);
                        (blend.Start, blend.StartGain) = (from.Pose, from.Current.ShakeGain);
                    }
                    var weight = blend.Weight;
                    _pose = CameraPose.Blend(blend.Start, _pose, weight);
                    _gain = float.Lerp(blend.StartGain, _gain, Math.Clamp(weight, 0, 1));
                }
            }
            _pose.Show(main);
        }
        else _gain = 1;

        Trauma = shakes.At(time.Total, main.Position);
        var amount = Trauma * Trauma * _gain * shakeScale;
        if (amount > 0) Shake(main, amount, time.Total * Settings.ShakeFrequency);

        void Look(Node node)
        {
            if (!node.Visible) return;
            if (node.Components is { } components)
            {
                if (components.VirtualCamera is not null && node != main.Node)
                {
                    var camera = node.Runtime.VirtualCamera!;
                    camera.Seen = _frame;
                    if (Usable(camera) && (best is null || camera.Current.Priority > best.Current.Priority
                        || camera.Current.Priority == best.Current.Priority && camera == Live))
                        best = camera;
                }
                PhotoMode ??= components.PhotoMode;
                if (components.Dialogue is not null || components.Subtitles is not null || components.Cutscene is not null) StoryNodes.Add(node);
                if (components.CameraShakeSource is { } settings)
                {
                    var source = node.Runtime.CameraShakeSource!;
                    source.Shakes = shakes;
                    if (settings.OnAppear && source.Seen != _frame - 1) source.Emit();
                    source.Seen = _frame;
                }
            }
            foreach (var child in node.Children) Look(child);
        }

        bool Usable(VirtualCamera camera) => camera.Seen == _frame && camera.Refresh() && camera.Current.Enabled;

        CameraPose Shoot(VirtualCamera camera)
        {
            var pose = camera.Evaluate(time.CameraDelta, aspect, clearance);
            camera.PlaceNode();
            return pose;
        }
    }

    private void Change(VirtualCamera? to, bool first, Camera main)
    {
        var from = Live;
        Live = to;
        if (to is null)
        {
            _blend = null;
            return;
        }
        var (seconds, ease) = Settings.Between(from?.Node, to.Node);
        // Turning back half-way takes as long as the way already made.
        if (_blend is { } running && running.From == to) seconds *= Math.Clamp(running.Weight, 0, 1);
        else to.Snap();
        seconds = _next?.Seconds ?? seconds;
        ease = _next?.Ease ?? ease;
        if (first || seconds <= 0) _blend = null;
        else if (from is not null && _blend is null) _blend = new() { From = from, Seconds = seconds, Ease = ease };
        else _blend = new() { Start = from is null ? CameraPose.Of(main) : _pose, StartGain = _gain, Seconds = seconds, Ease = ease };
    }

    private void Shake(Camera main, float amount, double t)
    {
        var steady = Stand.Of(main);
        var pose = CameraPose.Of(main);
        var offset = new Vector3(CameraShakes.Noise(0, t), CameraShakes.Noise(1, t), 0) * (Settings.ShakeOffset * amount);
        var angles = new Vector3(CameraShakes.Noise(2, t), CameraShakes.Noise(3, t), CameraShakes.Noise(4, t)) * (Settings.ShakeAngle * amount);
        (pose with
        {
            Position = pose.Position + Vector3.Transform(offset, pose.Rotation),
            Rotation = Quaternion.Normalize(pose.Rotation * Quaternion.CreateFromYawPitchRoll(angles.X, angles.Y, angles.Z)),
        }).Show(main);
        _shaken = (main, steady, Stand.Of(main));
    }

    /// <summary>
    /// Takes the shake out of the main camera again, so that what reads or moves it next starts from the steady picture.
    /// A position or rotation that a script has set since stays.
    /// </summary>
    internal void Restore()
    {
        if (_photo is { } photo)
        {
            _photo = null;
            if (photo.Hidden is { } hidden) hidden.Visible = true;
            Return(photo.Camera, photo.Steady, photo.Shown);
            photo.Lens.ShowLens(photo.Camera);
            if (photo.Camera.Node is null) photo.Camera.ViewBasis = photo.Basis;
        }
        if (_shaken is not { } shake) return;
        _shaken = null;
        Return(shake.Camera, shake.Steady, shake.Shaken);
    }

    /// <summary>Shows the photo mode's camera for one frame, until <see cref="Restore"/>.</summary>
    /// <param name="hidden">A node to leave out of the picture.</param>
    internal void ShowPhoto(Camera main, CameraPose pose, Node? hidden)
    {
        var (steady, lens, basis) = (Stand.Of(main), CameraPose.Of(main), main.Node is null ? main.ViewBasis : null);
        if (main.Node is null) main.ViewBasis = null;
        pose.Show(main);
        // A camera without a node leans through its basis alone.
        if (main.Node is null) main.ViewBasis = (pose.Forward, Vector3.Transform(Vector3.UnitY, pose.Rotation));
        if (hidden is { Visible: true }) hidden.Visible = false;
        else hidden = null;
        _photo = (main, steady, Stand.Of(main), lens, basis, hidden);
    }

    private static void Return(Camera camera, Stand steady, Stand shaken)
    {
        var now = Stand.Of(camera);
        if (camera.Node is { Transform: var transform })
        {
            if (now.Position == shaken.Position) transform.Position = steady.Position;
            if (now.Rotation == shaken.Rotation) transform.Rotation = steady.Rotation;
            return;
        }
        if (now.Position == shaken.Position) camera.Position = steady.Position;
        if (now.Yaw == shaken.Yaw) camera.Yaw = steady.Yaw;
        if (now.Pitch == shaken.Pitch) camera.Pitch = steady.Pitch;
    }

    /// <summary>Forgets the scene that ends, settings included.</summary>
    internal void Clear()
    {
        _settings = new();
        StoryNodes.Clear();
        (Live, _pinned, _blend, _next, _shaken, _photo, PhotoMode) = (null, null, null, null, null, null, null);
        (_gain, _frame, Trauma) = (1, 0, 0);
    }
}
