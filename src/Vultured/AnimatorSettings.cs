namespace Vultured;

/// <summary>A float an Animator starts with, read by its blend spaces and set from script.</summary>
public sealed record AnimatorParameter(string Name, float Value);

/// <summary>An authored <see cref="AnimatorLayer"/>.</summary>
public sealed record AnimatorLayerSettings
{
    public string Name { get; init; } = "Upper body";
    /// <summary>The clip or blend space the layer starts with, by name. Null leaves the layer empty until a script plays something.</summary>
    public string? Motion { get; init; }
    public float Weight { get; init; } = 1;
    /// <summary>Adds the difference from the clip's first frame to the pose below, instead of replacing that pose.</summary>
    public bool Additive { get; init; }
    public bool Loop { get; init; } = true;
    public float Speed { get; init; } = 1;
    /// <summary>The bones the layer moves, each with everything below it. Null or empty is the whole body.</summary>
    public string[]? Mask { get; init; }
}

/// <summary>
/// Plays a glTF's clips on the hierarchy that instantiating the asset placed under this node: the clips move its nodes,
/// and its skins pose the skinned Mesh Renderers there.
/// </summary>
public sealed record AnimatorSettings
{
    /// <summary>The glTF, GLB or OBJ asset whose clips and skins drive the hierarchy, relative to Assets.</summary>
    public string? Asset { get; init; }
    public int ClipIndex { get; init; } = -1;
    /// <summary>
    /// The clip to start with by name, instead of <see cref="ClipIndex"/>: one of the model's, or one of another humanoid as
    /// <c>Models/Walks.glb#Walk</c>. See <see cref="AnimationLibrary"/>.
    /// </summary>
    public string? Clip { get; init; }
    public float StartTime { get; init; }
    public float Speed { get; init; } = 1;
    public bool Loop { get; init; } = true;
    public bool Play { get; init; } = true;

    /// <summary>
    /// An <see cref="AnimatorController"/> asset (<c>.animator</c>) whose states choose the clips. It takes the place of the
    /// clip, blend space, start time and loop here. <see cref="Parameters"/> start its parameters with other values.
    /// </summary>
    public string? Controller { get; init; }

    // Scenes saved before these fields read as their type's default in the browser, so each one defaults to that.
    /// <summary>The blend space to start with, by name, instead of <see cref="ClipIndex"/>.</summary>
    public string? BlendSpace { get; init; }
    public AnimatorParameter[]? Parameters { get; init; }
    public BlendSpaceSettings[]? BlendSpaces { get; init; }
    /// <summary>Layers over the clip or blend space, applied in order.</summary>
    public AnimatorLayerSettings[]? Layers { get; init; }
    public RootMotionMode RootMotion { get; init; }
    /// <summary>Also takes the up and down motion of the root bone, for climbs and jumps. Has no effect with <see cref="RootMotionMode.Character"/>.</summary>
    public bool RootMotionVertical { get; init; }
    /// <summary>The bone whose motion is the root motion. Null is the topmost joint of the first skin.</summary>
    public string? RootBone { get; init; }
    /// <summary>IK, look at and foot placement over the animated pose, applied in order.</summary>
    public AnimatorConstraintSettings[]? Constraints { get; init; }
    /// <summary>What happens while no camera sees the model.</summary>
    public AnimatorCulling Culling { get; init; }
    /// <summary>Fewer poses per second beyond some distances, in any order. Null or empty takes one every frame.</summary>
    public AnimatorUpdateRate[]? UpdateRates { get; init; }
    /// <summary>Holds each pose of a lower rate until the next one instead of blending to it.</summary>
    public bool HoldPose { get; init; }

    /// <summary>
    /// An animator over <paramref name="model"/> with these settings. A name the model does not have, for example after a new
    /// export renamed a clip, is reported and left out. <paramref name="controller"/> is what <see cref="Controller"/> names, or
    /// one made in code; load it with <see cref="AppServices.LoadAnimatorController"/>. Clips of other characters come from
    /// <paramref name="library"/>, which is <see cref="AppServices.AnimationLibrary"/>.
    /// </summary>
    public Animator Create(ModelInstance model, AnimatorController? controller = null, AnimationLibrary? library = null) => Create(model, controller, report: true, library);

    internal Animator Create(ModelInstance model, bool report) => Create(model, null, report);

    internal Animator Create(ModelInstance model, AnimatorController? controller, bool report, AnimationLibrary? library = null)
    {
        var animator = new Animator(model) { Loop = Loop || controller is not null, Speed = Speed, Library = library, Quiet = !report };
        foreach (var parameter in Parameters ?? []) animator.SetFloat(parameter.Name, parameter.Value);
        foreach (var space in BlendSpaces ?? [])
        {
            var points = space.Points.Where(point => animator.FindClip(point.Clip) >= 0).ToArray();
            foreach (var point in space.Points.Except(points)) Report($"blend space '{space.Name}' uses the missing clip '{point.Clip}'.");
            Attempt(() => animator.AddBlendSpace(space with { Points = points }));
        }
        foreach (var layer in Layers ?? []) Attempt(() => animator.AddLayer(layer));
        if (RootMotion != RootMotionMode.Off) Attempt(() => animator.UseRootMotion(RootMotion, RootBone, RootMotionVertical));
        if (controller is not null) Attempt(() => animator.SetController(controller, Report));
        else if (string.IsNullOrEmpty(Clip)) animator.Select((uint)ClipIndex < (uint)model.Clips.Count ? ClipIndex : -1, StartTime);
        else
        {
            var clip = animator.FindClip(Clip);
            if (clip < 0) Report($"the clip '{Clip}' is missing.");
            animator.Select(clip, StartTime);
        }
        if (controller is null && !string.IsNullOrEmpty(BlendSpace))
            Attempt(() =>
            {
                animator.Play(BlendSpace);
                animator.Seek(StartTime);
            });
        AddConstraints(animator, Report);
        (animator.Culling, animator.HoldPose) = (Culling, HoldPose);
        if (UpdateRates is { Length: > 0 }) Attempt(() => animator.UpdateRates = UpdateRates);
        (animator.Playing, animator.Quiet) = (Play, false);
        return animator;

        void Attempt(Action action)
        {
            try { action(); }
            catch (ArgumentException error) { Report(error.Message); }
        }

        void Report(string problem)
        {
            if (report) Log.Write(LogLevel.Warning, $"Animator on '{model.Root.Name}': {problem}", new(LogTopic.Game, model.Root));
        }
    }

    /// <summary>Adds the authored constraints alone, reporting and leaving out those the model has no bones for.</summary>
    internal void AddConstraints(Animator animator, Action<string> report)
    {
        foreach (var constraint in Constraints ?? [])
            try
            {
                animator.AddConstraint(constraint.Create(id =>
                {
                    var target = FindNode(animator.Model.Root, id);
                    if (target is null) report($"constraint '{constraint.Name}' follows a node that is not in the scene.");
                    return target;
                }));
            }
            catch (ArgumentException error) { report(error.Message); }

        static Node? FindNode(Node within, string id)
        {
            while (within.Parent is { } parent) within = parent;
            return Guid.TryParse(id, out var guid) ? Scene.AuthoredNodes(within).FirstOrDefault(node => node.Id == guid) : null;
        }
    }
}
