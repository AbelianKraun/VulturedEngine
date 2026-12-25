using System.Numerics;

namespace Vultured;

public sealed partial class Scene
{
    /// <summary>What the scene's animators cost: how many took a pose in the last frame and how many nobody saw.</summary>
    public SceneAnimation Animation { get; } = new();

    /// <summary>Loads an animator controller by its asset key; the same key gives the same controller.</summary>
    internal Func<string, AnimatorController?>? ResolveAnimatorController { get; set; }

    /// <summary>An animator with a component's settings and the controller it names. One that cannot be read is reported and left out.</summary>
    internal Animator CreateAnimator(AnimatorSettings settings, ModelInstance model, bool report = true)
    {
        AnimatorController? controller = null;
        if (settings.Controller is { Length: > 0 } key)
            try { controller = ResolveAnimatorController?.Invoke(key) ?? throw new FileNotFoundException($"There is no animator controller '{key}'."); }
            catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or KeyNotFoundException or UnauthorizedAccessException)
            {
                if (report) Log.Write(LogLevel.Warning, $"Animator on '{model.Root.Name}': {error.Message}", new(LogTopic.Game, model.Root));
            }
        return settings.Create(model, controller, report, AnimationLibrary);
    }
}

/// <summary>
/// Decides which animators of a scene take a new pose each frame, from what the cameras saw in the last one, and gives those
/// that come into view the right pose before they are drawn. The counts are of the last frame.
/// </summary>
public sealed class SceneAnimation
{
    /// <summary>Spreads the poses of a crowd evenly over the frames, whatever its size.</summary>
    private const float Golden = 0.618034f;

    private readonly AnimationViewers _viewers = new();
    private readonly List<Camera> _cameras = [];
    private readonly List<(Animator Animator, float Urgency, int Order)> _due = [];
    private readonly HashSet<Node> _scripted = [];
    // Nodes that show what no camera sees itself: mirrors, lamps with shadows, probes.
    private readonly List<Node> _windows = [];
    private long _windowsAt = -1, _scriptedAt = -1;
    private Dictionary<Node, Animator>? _animators;
    private float _lodBias = 1;

    /// <summary>
    /// False poses every animator in every frame, whatever its settings say, to compare or to look for a fault. It is not
    /// saved with the scene.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>All the animators of the scene.</summary>
    public int Animators => _animators?.Count ?? 0;

    /// <summary>Those that took a new pose, the ones that came into view included.</summary>
    public int Posed { get; private set; }

    /// <summary>Those that blended two poses, by their update rates or because the budget went to others.</summary>
    public int Reduced { get; private set; }

    /// <summary>Those that nobody saw, whose clips went on without a pose.</summary>
    public int Culled { get; private set; }

    /// <summary>Those that nobody saw and that stood still.</summary>
    public int Stopped { get; private set; }

    /// <summary>Chooses who takes a pose in the frame that begins.</summary>
    internal void Plan(Dictionary<Node, Animator> animators, IEnumerable<Behaviour> scripts, float seconds, QualityTier tier)
    {
        _animators = animators;
        _lodBias = tier.LodBias;
        if (_scriptedAt != Node.Edits)
        {
            _scriptedAt = Node.Edits;
            _scripted.Clear();
            foreach (var script in scripts) _scripted.Add(script.Node);
        }
        _due.Clear();
        (Posed, Reduced, Culled, Stopped) = (0, 0, 0, 0);
        var order = 0;
        foreach (var animator in animators.Values)
        {
            (animator.Scripted, animator.ScriptedAt) = (_scripted, _scriptedAt);
            animator.Plan(seconds, Enabled, animator.ViewDistance / _lodBias, ++order * Golden % 1);
            if (!animator.WantsPose) continue;
            Posed++;
            if (!animator.Unlimited) _due.Add((animator, animator.Urgency(seconds), order));
        }
        if (Enabled && _due.Count > tier.AnimationPoses)
        {
            // Those that waited longest come first, so everyone gets a turn; near ones wait less.
            _due.Sort(static (a, b) => b.Urgency.CompareTo(a.Urgency) is not 0 and var first ? first : a.Order.CompareTo(b.Order));
            for (var index = tier.AnimationPoses; index < _due.Count; index++) _due[index].Animator.Postpone();
            Posed -= _due.Count - tier.AnimationPoses;
        }
        foreach (var animator in animators.Values)
            switch (animator.UpdateState)
            {
                case AnimatorUpdate.Reduced: Reduced++; break;
                case AnimatorUpdate.Culled: Culled++; break;
                case AnimatorUpdate.Stopped: Stopped++; break;
            }
    }

    /// <summary>The animator on <paramref name="node"/>, if this scene plays one there.</summary>
    internal Animator? Of(Node node) => _animators?.GetValueOrDefault(node);

    /// <summary>The animator on <paramref name="node"/> or the nearest node above it.</summary>
    internal Animator? Above(Node node)
    {
        if (_animators is null) return null;
        for (var above = node; above is not null; above = above.Parent)
            if (_animators.TryGetValue(above, out var animator)) return animator;
        return null;
    }

    /// <summary>Whether a behaviour runs on <paramref name="node"/>, as of the start of the frame.</summary>
    internal bool HasScript(Node node) => _scripted.Contains(node);

    internal void Follow(Dictionary<Node, Animator> animators) => _animators = animators;

    /// <summary>Lets go of the animators of a player that stops.</summary>
    internal void Release(Dictionary<Node, Animator> animators)
    {
        if (ReferenceEquals(_animators, animators)) _animators = null;
    }

    /// <summary>
    /// Tells the animators of the loaded scenes who sees them, once every camera and node is where the frame draws it.
    /// Without <paramref name="views"/>, or with <paramref name="picture"/>, <paramref name="camera"/> sees too.
    /// </summary>
    internal static void Look(IReadOnlyList<Scene> scenes, Camera camera, ReadOnlySpan<View> views, float aspect, QualityTier tier, bool picture = false)
    {
        if (scenes.All(static scene => scene.Animation.Animators == 0)) return;
        var (first, viewers, cameras) = (scenes[0], scenes[0].Animation._viewers, scenes[0].Animation._cameras);
        viewers.Clear();
        cameras.Clear();
        var shadows = first.Lighting.ShadowDistance * tier.ShadowDistance;
        foreach (var view in views)
        {
            var shape = view.Target is { Height: > 0 } target ? (float)target.Width / target.Height * view.Viewport.Width / view.Viewport.Height
                : aspect * view.Viewport.Width / view.Viewport.Height;
            viewers.Add(view.Camera, shape, shadows);
            cameras.Add(view.Camera);
        }
        if (views.IsEmpty || picture)
        {
            viewers.Add(camera, aspect, shadows);
            cameras.Add(camera);
        }
        if (tier.RayTracing && first.Rendering.RayTracing is { } rays && (rays.Shadows || rays.Reflections || rays.DiffuseGlobalIllumination || rays.BuildGeometry))
            viewers.SeeEverything();
        if (shadows > 0)
        {
            if (first.Rendering.TimeOfDay is { } clock)
            {
                viewers.AddSun(-clock.SunDirection);
                viewers.AddSun(-clock.MoonDirection);
            }
            else if (first.SunNode is { } sun) viewers.AddSun(LightGather.Forward(sun.WorldMatrix));
        }
        var wide = aspect;
        foreach (var view in views)
            if (view.Target is { Height: > 0 } target) wide = MathF.Max(wide, (float)target.Width / target.Height);
        foreach (var scene in scenes)
            foreach (var node in scene.Animation.Windows(scene.Root))
                if (node.VisibleInHierarchy && node.Mirror is { Enabled: true }) viewers.AddMirror(node, wide, cameras);
        foreach (var scene in scenes)
            foreach (var node in scene.Animation.Windows(scene.Root))
                if (node.VisibleInHierarchy && Reach(node.Components) is > 0 and var range) viewers.AddLamp(node.WorldMatrix.Translation, range);
        foreach (var scene in scenes) scene.Animation.Look(viewers);
    }

    private void Look(AnimationViewers viewers)
    {
        if (_animators is null) return;
        foreach (var (node, animator) in _animators)
        {
            if (!node.VisibleInHierarchy)
            {
                animator.See(false, animator.ViewDistance);
                continue;
            }
            var seen = viewers.Sees(animator.MotionBounds, out var distance);
            if (animator.See(seen, distance)) Posed++;
        }
    }

    private List<Node> Windows(Node root)
    {
        if (_windowsAt == Node.Edits) return _windows;
        _windowsAt = Node.Edits;
        _windows.Clear();
        Collect(root);
        return _windows;

        void Collect(Node node)
        {
            if (node.Mirror is not null || Reach(node.Components) > 0) _windows.Add(node);
            var children = node.Children;
            for (var index = 0; index < children.Count; index++) Collect(children[index]);
        }
    }

    /// <summary>How far the shadows or the pictures of a node's components take in what is around it.</summary>
    private static float Reach(NodeComponents? components)
    {
        var reach = 0f;
        if (components is null) return reach;
        if (components.PointLight is { CastShadows: true } point) reach = MathF.Max(reach, point.Range);
        if (components.SpotLight is { CastShadows: true } spot) reach = MathF.Max(reach, spot.Range);
        if (components.AreaLight is { CastShadows: true } area) reach = MathF.Max(reach, area.Range + area.Size.Length());
        if (components.Projector is { Enabled: true, CastShadows: true } projector) reach = MathF.Max(reach, projector.Far);
        // What a probe takes in reaches past the box that shows it.
        if (components.ReflectionProbe is { Mode: ReflectionProbeMode.Realtime } probe)
            reach = MathF.Max(reach, 2 * MathF.Max(probe.Radius, probe.Size.Length()));
        return reach;
    }
}
