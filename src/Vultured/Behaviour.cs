using System.Diagnostics.CodeAnalysis;
using Silk.NET.Input;

namespace Vultured;

/// <summary>
/// A C# component attached to a scene node and run by a game host. Its public fields and properties of the supported types
/// are editable per node and set before <see cref="Start"/>; see <see cref="BehaviourFields"/>.
/// </summary>
// The browser build trims unused members. This keeps the fields of every script, which only reflection sets.
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
public abstract class Behaviour
{
    public Node Node { get; internal set; } = null!;
    public Scene Scene { get; internal set; } = null!;
    public IInputContext Input { get; internal set; } = null!;
    public AppServices App { get; internal set; } = null!;

    /// <summary>The timers and waits this behaviour owns.</summary>
    internal ScriptContext Context { get; set; } = null!;

    /// <summary>Runs once when the behaviour is attached. It may be <c>async void</c> and await <see cref="AppServices.Delay"/>.</summary>
    public virtual void Start() { }

    /// <summary>Runs every frame, also while <see cref="Time.Scale"/> is 0.</summary>
    public virtual void Update(Time time) { }

    /// <summary>
    /// Runs before each physics step, after this frame's Update: none, one or several times a frame, always with the same
    /// <see cref="Time.Delta"/> (1/60 s). Apply forces here so they do not depend on the frame rate.
    /// </summary>
    public virtual void FixedUpdate(Time time) { }

    /// <summary>
    /// Runs every frame after the Update of every script and after physics and animation moved the nodes, before the frame
    /// is drawn. A camera that follows a node reads its final position here.
    /// </summary>
    public virtual void LateUpdate(Time time) { }

    /// <summary>
    /// Playback on this node's Animator passed a marker of a clip. Runs before <see cref="Update"/>, with the model already in
    /// this frame's pose, once for each pass however long the frame.
    /// </summary>
    public virtual void OnAnimationEvent(AnimationEvent marker) { }

    /// <summary>
    /// The state machine of a layer of this node's Animator went to another state. Runs before <see cref="Update"/> and before
    /// the events of the clips, in the frame that shows the first of the new state. <c>change.Enters("Jump")</c> and
    /// <c>change.Exits("Air")</c> tell what began and ended.
    /// </summary>
    public virtual void OnAnimationState(AnimatorStateChange change) { }

    /// <summary>
    /// Runs when the behaviour is removed or its scene ends. Afterwards its timers end and what it awaits is cancelled.
    /// </summary>
    public virtual void Stop() { }

    /// <summary>
    /// The node's body or character began to touch another collider. The collision callbacks run on the main thread after
    /// the physics step, at most once per pair and step, on the scripts of both nodes. One of the two must be a dynamic
    /// body or a character. In the browser only 2D bodies and characters touch things, because nothing simulates 3D bodies.
    /// </summary>
    public virtual void OnCollisionEnter(Collision collision) { }

    /// <summary>Runs after every later step in which the two still touch. A pair at rest stops reporting once both bodies sleep.</summary>
    public virtual void OnCollisionStay(Collision collision) { }

    /// <summary>The two no longer touch, or the other body was destroyed. Every enter gets one exit unless the behaviour stops first.</summary>
    public virtual void OnCollisionExit(Collision collision) { }

    /// <summary>
    /// <paramref name="other"/> came into this node's trigger, or this node went into the trigger of <paramref name="other"/>.
    /// One of the two must move: a dynamic or kinematic body, or a character. Bodies without a node are not reported. In the
    /// browser only 2D bodies and characters enter triggers.
    /// </summary>
    public virtual void OnTriggerEnter(Node other) { }

    /// <summary>The overlap ended, or the other body was destroyed. Every enter gets one exit unless the behaviour stops first.</summary>
    public virtual void OnTriggerExit(Node other) { }

    /// <summary>Pieces came off the Breakable of this node, or what had come off broke again; see <see cref="BreakEvent.From"/>.</summary>
    public virtual void OnBreak(BreakEvent broken) { }

    /// <summary>A <c>do</c> step of this node's dialogue ran, or a Call step of a cutscene that names this node.</summary>
    public virtual void OnStoryEvent(StoryEvent raised) { }

    /// <summary>A Send event task of a state machine or a behaviour tree sent an event to this node.</summary>
    public virtual void OnLogicEvent(Logic.LogicEvent raised) { }

    /// <summary>Whether the script overrides a collision or trigger callback. Physics reports contacts only for nodes that listen.</summary>
    internal bool ListensToContacts => ListensToCollisions || Overrides(nameof(OnTriggerEnter)) || Overrides(nameof(OnTriggerExit));

    private bool? _listensToCollisions;
    internal bool ListensToCollisions => _listensToCollisions ??=
        Overrides(nameof(OnCollisionEnter)) || Overrides(nameof(OnCollisionStay)) || Overrides(nameof(OnCollisionExit));

    private bool Overrides(string callback)
    {
        var argument = callback.StartsWith("OnTrigger", StringComparison.Ordinal) ? typeof(Node) : typeof(Collision);
        return GetType().GetMethod(callback, [argument])?.DeclaringType != typeof(Behaviour);
    }
}
