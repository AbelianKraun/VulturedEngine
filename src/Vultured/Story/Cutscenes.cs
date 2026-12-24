using System.Globalization;
using System.Numerics;
using Vultured.Animation;
using Vultured.Ui;

namespace Vultured;

/// <summary>A cutscene going on.</summary>
public sealed class Cutscene
{
    /// <summary>A step under way: <see cref="Update"/> says when it is over, and <see cref="Finish"/> puts everything where it ends.</summary>
    private abstract class Running
    {
        public abstract bool Update(float seconds);
        /// <summary>False when it cannot be passed over yet, as a choice cannot.</summary>
        public virtual bool Finish() => true;
        public virtual void Cancel() { }
    }

    private readonly Cutscenes _owner;
    private readonly SceneStory _story;
    private readonly StoryShots _shots;
    private readonly List<Running> _running = [];
    private Running? _waiting;
    private int _next;
    private bool _skipping;

    internal Cutscene(Cutscenes owner, SceneStory story, IReadOnlyList<CutsceneStep> steps, Node? node, CutsceneSettings settings)
    {
        (_owner, _story, Steps, Node, Settings) = (owner, story, steps, node, settings);
        _shots = new(story.Scene);
        CanSkip = settings.Skippable;
    }

    public IReadOnlyList<CutsceneStep> Steps { get; }
    /// <summary>The node of the component, or the one the script gave.</summary>
    public Node? Node { get; }
    public CutsceneSettings Settings { get; }
    /// <summary>The step begun last, or -1.</summary>
    public int Index => _next - 1;
    public bool IsOver { get; private set; }
    /// <summary>The player may skip it. A script can turn it on after the first showing.</summary>
    public bool CanSkip { get; set; }

    /// <summary>Waits until it is over, played or skipped.</summary>
    public Task Finished() => _story.App.Until(() => IsOver);

    /// <summary>
    /// Goes to the end at once, as if every step had run: nodes stand where they were going, events are raised and the
    /// dialogues' actions run. A dialogue with a choice stops there for the player's answer and the skip goes on after it.
    /// </summary>
    public void Skip()
    {
        if (IsOver || _skipping) return;
        _skipping = true;
        Hurry();
    }

    internal bool IsSkipping => _skipping;
    internal string SkipLabel => _owner.SkipLabel;

    /// <summary>Ends it where it is.</summary>
    public void Stop() => Stop(quiet: false);

    /// <param name="quiet">Tells nobody.</param>
    internal void Stop(bool quiet)
    {
        if (IsOver) return;
        IsOver = true;
        foreach (var running in _running.ToArray()) running.Cancel();
        _running.Clear();
        _shots.End();
        _owner.End(this, quiet);
    }

    internal void Update(float seconds)
    {
        if (IsOver) return;
        if (_skipping)
        {
            Hurry();
            return;
        }
        foreach (var running in _running.ToArray())
        {
            if (!running.Update(seconds)) continue;
            _running.Remove(running);
            if (running == _waiting) _waiting = null;
            if (IsOver || _skipping) return;
        }
        while (_waiting is null && _next < Steps.Count && !IsOver && !_skipping)
        {
            var step = Steps[_next++];
            if (Begin(step) is not { } running || running.Update(0)) continue;
            _running.Add(running);
            if (step.WaitForEnd) _waiting = running;
        }
        if (_next >= Steps.Count && _running.Count == 0) Stop();
    }

    private void Hurry()
    {
        while (!IsOver)
        {
            foreach (var running in _running.ToArray())
            {
                if (!running.Finish()) return;
                _running.Remove(running);
                if (IsOver) return;
            }
            if (_next >= Steps.Count) break;
            if (Begin(Steps[_next++]) is { } next) _running.Add(next);
        }
        Stop();
    }

    private Running? Begin(CutsceneStep step)
    {
        var node = step.TargetNode is null ? Node : Find(step.TargetNode, step);
        switch (step.Action)
        {
            case CutsceneAction.Wait: return new Pause(step.Seconds);
            case CutsceneAction.Shot:
                var cut = _skipping ? 0 : step.Seconds;
                if (step.TargetNode is null && Node?.Components?.VirtualCamera is null) _shots.End(cut);
                else if (node?.Components?.VirtualCamera is null) return Fail(step, "the node has no Virtual camera.");
                else _shots.Show(node, cut, step.Ease);
                return new Pause(step.Seconds);
            case CutsceneAction.Move:
                if (step.ToNode is null || Find(step.ToNode, step) is not { } goal) return Fail(step, "choose the node to move to.");
                return node is null ? null : new Moving(node, goal, step);
            case CutsceneAction.Animate:
                if (node is null || _story.AnimatorOf(node) is not { } animator) return Fail(step, "the node has no running Animator.");
                try { return new Playing(animator, step); }
                catch (ArgumentException error) { return Fail(step, error.Message); }
            case CutsceneAction.Line: return _skipping ? null : new Saying(_story, step);
            case CutsceneAction.Dialogue:
                try
                {
                    var dialogue = _story.Dialogue;
                    var talk = step.Dialogue is { Length: > 0 } asset
                        ? dialogue.Start(asset, step.StartAt, node, (node?.Components?.Dialogue ?? new()) with { StartAt = null })
                        : dialogue.Start(node ?? throw new ArgumentException("choose a dialogue file."));
                    return new Talking(this, talk);
                }
                catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or KeyNotFoundException or UnauthorizedAccessException)
                {
                    return Fail(step, error.Message);
                }
            case CutsceneAction.Fade:
                _owner.Fade(step.Cover, _skipping ? 0 : step.Seconds, step.Color);
                return new Pause(step.Seconds, () => _owner.Fade(step.Cover, 0, step.Color));
            case CutsceneAction.Parameter:
                if (node is null || _story.AnimatorOf(node) is not { } driven) return Fail(step, "the node has no running Animator.");
                try { Set(driven, step); }
                catch (ArgumentException error) { return Fail(step, error.Message); }
                if (step.State is not { Length: > 0 } state) return null;
                if (driven.StateMachine is not { } machine || !machine.Has(state)) return Fail(step, $"the animator has no state '{state}' to wait for.");
                return new Entering(machine, state, () => Fail(step, $"the animator has not come to the state '{state}' yet."));
            default:
                if (step.Event is not { Length: > 0 } name) return Fail(step, "give the event a name.");
                _owner.RaiseEvent(new(name, step.Argument ?? "", node));
                return null;
        }
    }

    /// <summary>Gives a parameter of the controller its value: a trigger needs none.</summary>
    private static void Set(Animator animator, CutsceneStep step)
    {
        if (step.Parameter is not { Length: > 0 } name)
        {
            if (step.State is { Length: > 0 }) return;
            throw new ArgumentException("name a parameter or a state.");
        }
        var value = step.Value?.Trim() ?? "";
        switch (animator.ParameterKind(name))
        {
            case null: throw new ArgumentException($"the controller has no parameter '{name}'.");
            case AnimatorParameterKind.Trigger: animator.SetTrigger(name); break;
            case AnimatorParameterKind.Bool when value.Length == 0: animator.SetBool(name, true); break;
            case AnimatorParameterKind.Bool when bool.TryParse(value, out var on): animator.SetBool(name, on); break;
            case AnimatorParameterKind.Int when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole): animator.SetInt(name, whole); break;
            case AnimatorParameterKind.Float when float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && float.IsFinite(number): animator.SetFloat(name, number); break;
            case var kind: throw new ArgumentException($"'{value}' is no value for the {kind.ToString()!.ToLowerInvariant()} '{name}'.");
        }
    }

    private Node? Find(string id, CutsceneStep step)
    {
        var node = ElectricArcState.ResolveNode(_story.Scene.Root, id);
        if (node is null) Fail(step, $"the scene has no node {id}.");
        return node;
    }

    private Running? Fail(CutsceneStep step, string message)
    {
        _story.App.Problems.Report($"Cutscene step {_next} ({step.Action}): {message}", Node);
        return null;
    }

    private sealed class Pause(float seconds, Action? finish = null) : Running
    {
        private float _left = seconds;
        public override bool Update(float passed) => (_left -= passed) <= 0;

        public override bool Finish()
        {
            finish?.Invoke();
            return true;
        }
    }

    private sealed class Moving : Running
    {
        private readonly Node _node, _goal;
        private readonly CutsceneStep _step;
        private readonly (Vector3 Position, Quaternion Rotation) _from;
        private float _age;

        public Moving(Node node, Node goal, CutsceneStep step) => (_node, _goal, _step, _from) = (node, goal, step, Place(node));

        private static (Vector3, Quaternion) Place(Node node) =>
            Matrix4x4.Decompose(node.WorldMatrix, out _, out var rotation, out var position) ? (position, rotation) : (node.WorldMatrix.Translation, Quaternion.Identity);

        public override bool Update(float seconds)
        {
            _age += seconds;
            var share = _step.Seconds > 0 ? Math.Clamp(_age / _step.Seconds, 0, 1) : 1;
            Put(share);
            return share >= 1;
        }

        public override bool Finish()
        {
            Put(1);
            return true;
        }

        private void Put(float share)
        {
            var amount = share >= 1 ? 1 : Easing.Evaluate(_step.Ease, share);
            // The goal may move meanwhile, such as a seat in a car.
            var (position, rotation) = Place(_goal);
            position = Vector3.Lerp(_from.Position, position, amount);
            rotation = Quaternion.Slerp(_from.Rotation, rotation, Math.Clamp(amount, 0, 1));
            if (_node.Parent is { } parent && Matrix4x4.Invert(parent.WorldMatrix, out var inverse))
            {
                position = Vector3.Transform(position, inverse);
                rotation = Quaternion.Inverse(Place(parent).Item2) * rotation;
            }
            (_node.Transform.Position, _node.Transform.Rotation) = (position, Quaternion.Normalize(rotation));
        }
    }

    private sealed class Playing : Running
    {
        private readonly Animator _animator;
        private float _fade;

        public Playing(Animator animator, CutsceneStep step)
        {
            (_animator, _fade) = (animator, step.Seconds);
            animator.Play(step.Clip ?? "", step.Seconds);
        }

        /// <summary>A clip that repeats has no end, so it counts as over once it is faded in.</summary>
        public override bool Update(float seconds) => (_fade -= seconds) <= 0 && (_animator.Loop || _animator.Base.Finished);

        public override bool Finish()
        {
            if (!_animator.Loop && _animator.ClipIndex is >= 0 and var clip) _animator.Seek(_animator.Model.Clips[clip].Duration);
            return true;
        }
    }

    /// <summary>Waits until a controller is in a state.</summary>
    private sealed class Entering(AnimatorStateMachine machine, string state, Action late) : Running
    {
        private const float Patience = 10;
        private float _age;

        public override bool Update(float seconds)
        {
            if (machine.IsIn(state)) return true;
            if (_age <= Patience && (_age += seconds) > Patience) late();
            return false;
        }

        public override bool Finish()
        {
            if (!machine.IsIn(state)) machine.Play(state);
            return true;
        }
    }

    private sealed class Saying : Running
    {
        private readonly Subtitle _subtitle;
        private readonly StoryVoice? _voice;
        private float _left;

        public Saying(SceneStory story, CutsceneStep step)
        {
            _subtitle = story.Subtitles.Show(step.Text ?? "", float.PositiveInfinity, step.Speaker, step.Color == Vector3.Zero ? Vector3.One : step.Color,
                step.Key is { Length: > 0 } key ? key : null);
            _subtitle.Always = step.Voice is not { Length: > 0 };
            _voice = step.Voice is { Length: > 0 } voice ? StoryVoice.Play(story.App, voice) : null;
            _left = step.Seconds > 0 ? step.Seconds : _voice is null ? Subtitles.ReadingTime(_subtitle.Text) : 0;
        }

        public override bool Update(float seconds)
        {
            _voice?.Update(seconds);
            if ((_left -= seconds) > 0 || _voice is { IsFinished: false }) return false;
            Cancel();
            return true;
        }

        public override bool Finish()
        {
            Cancel();
            return true;
        }

        public override void Cancel()
        {
            _subtitle.Hide();
            _voice?.Dispose();
        }
    }

    private sealed class Talking : Running
    {
        private readonly Conversation _talk;

        public Talking(Cutscene cutscene, Conversation conversation) => (_talk = conversation).Cutscene = cutscene;

        public override bool Update(float seconds) => _talk.IsOver;
        public override bool Finish() => _talk.Skip();
        public override void Cancel() => _talk.Stop();
    }
}

/// <summary>
/// The cutscenes of a scene, as <c>App.Cutscenes</c>: lists of steps from a Cutscene component or a script. One plays at a
/// time: another ends it. They run on game time.
/// </summary>
public sealed class Cutscenes
{
    /// <summary>Shares of the picture's height a second.</summary>
    private const float BarSpeed = 0.4f;

    private readonly SceneStory _story;
    private readonly ScriptEvent<Cutscene> _started = new(), _ended = new();
    private readonly ScriptEvent<StoryEvent> _event = new();
    private CutsceneScreen? _screen;
    private (float From, float To, float Seconds, float Age) _fade;

    internal Cutscenes(SceneStory story) => _story = story;

    /// <summary>The cutscene that plays, or null.</summary>
    public Cutscene? Current { get; private set; }

    /// <summary>What the button that skips says, and its key in the translations.</summary>
    public string SkipText { get; set; } = "Skip";
    public string SkipKey { get; set; } = "cutscene.skip";
    internal string SkipLabel => _story.Dialogue.Say(SkipKey, SkipText);

    public event Action<Cutscene> Started { add => _started.Add(value); remove => _started.Remove(value); }
    /// <summary>It is over: played to the end, skipped or stopped. One that a handler plays gives way when this one ended for another.</summary>
    public event Action<Cutscene> Ended { add => _ended.Add(value); remove => _ended.Remove(value); }
    /// <summary>A Call step ran. The scripts of the step's node get the same as <see cref="Behaviour.OnStoryEvent"/>, before.</summary>
    public event Action<StoryEvent> EventRaised { add => _event.Add(value); remove => _event.Remove(value); }

    /// <summary>Plays the Cutscene component of a node.</summary>
    /// <exception cref="ArgumentException">The node has none, or a setting is out of range.</exception>
    public Cutscene Play(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var settings = node.Components?.Cutscene ?? throw new ArgumentException($"Node '{node.Name}' has no Cutscene component.", nameof(node));
        return Play(settings, node);
    }

    /// <summary>Plays steps that a script put together.</summary>
    /// <param name="node">The node that steps without a target are about.</param>
    /// <exception cref="ArgumentException">A setting is out of range; the message names the step.</exception>
    public Cutscene Play(CutsceneSettings settings, Node? node = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        End();
        var cutscene = Current = new(this, _story, settings.Steps, node, settings);
        if (settings.BlockInput && _story.Gui is { } gui)
        {
            _screen = new(this, cutscene);
            _story.FreeCursor(_screen);
            gui.ShowModal(_screen);
        }
        _started.Raise(cutscene);
        cutscene.Update(0);
        return cutscene;
    }

    /// <summary>Skips the cutscene that plays, if any, whether or not the player may.</summary>
    public void Skip() => Current?.Skip();

    /// <summary>How much of the picture is covered, from 0 to 1.</summary>
    public float Cover { get; private set; }
    /// <summary>The colour that covers it, sRGB 0..1.</summary>
    public Vector3 FadeColor { get; private set; }

    /// <summary>
    /// Covers the picture, or uncovers it with 0, over some seconds of game time. It stays so, also after the cutscene, until
    /// the next fade or the end of the scene. The dialogue box and the subtitles stay in front.
    /// </summary>
    /// <param name="color">sRGB 0..1; null keeps the last one, which is black at first.</param>
    public void Fade(float cover, float seconds = 1, Vector3? color = null)
    {
        if (!(cover is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(cover), cover, "The cover must be from 0 to 1.");
        if (!(seconds >= 0) || !float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "The time must be zero or positive.");
        // Uncovering in another colour would flash.
        if (color is { } own && (cover > 0 || Cover == 0)) FadeColor = own;
        _fade = (Cover, cover, seconds, 0);
        if (seconds == 0) Cover = cover;
    }

    /// <summary>The share of the height that each black bar covers now.</summary>
    internal float Bars { get; private set; }

    internal void RaiseEvent(StoryEvent raised)
    {
        _story.Dispatch(raised);
        _event.Raise(raised);
    }

    /// <summary>Ends the cutscene that plays, and any that a handler of <see cref="Ended"/> plays instead.</summary>
    private void End()
    {
        Current?.Stop();
        while (Current is { } another) another.Stop(quiet: true);
    }

    internal void End(Cutscene cutscene, bool quiet)
    {
        if (_screen is { } screen && screen.Cutscene == cutscene)
        {
            _screen = null;
            _story.Gui?.CloseModal(screen);
            _story.ReleaseCursor(screen);
        }
        if (Current == cutscene) Current = null;
        if (!quiet) _ended.Raise(cutscene);
    }

    internal void Update(float seconds, float real)
    {
        if (Cover != _fade.To)
        {
            _fade.Age += seconds;
            Cover = _fade.Age >= _fade.Seconds ? _fade.To : float.Lerp(_fade.From, _fade.To, _fade.Age / _fade.Seconds);
        }
        Current?.Update(seconds);
        var bars = Current?.Settings.Letterbox ?? 0;
        Bars = Bars < bars ? MathF.Min(bars, Bars + seconds * BarSpeed) : MathF.Max(bars, Bars - seconds * BarSpeed);
        _screen?.Update(_story.Gui!, real);
    }

    internal void Close()
    {
        End();
        Cover = 0;
    }

    /// <summary>Whether something is drawn over the picture.</summary>
    internal bool Covers => Cover > 0 || Bars > 0;
}

/// <summary>
/// Holds the game's input during a cutscene. The first press of anything shows the Skip button and the second one on it, or
/// Escape or a gamepad's B, skips, so a stray touch loses nothing.
/// </summary>
internal sealed class CutsceneScreen : Dialog
{
    private const float ShowSeconds = 3;
    private readonly Button _skip;
    private readonly Cutscenes _owner;
    private float _left;

    public CutsceneScreen(Cutscenes owner, Cutscene cutscene) : base("")
    {
        Cutscene = cutscene;
        Clear();
        (Background, DimsScreen, CloseOnCancel) = (false, false, false);
        (HorizontalAlign, VerticalAlign) = (Align.Stretch, Align.Stretch);
        Add(new Anything(this));
        _skip = Add(new SkipButton(this) { HorizontalAlign = Align.End, VerticalAlign = Align.End, Margin = new(24), Visible = false });
        _skip.Clicked += cutscene.Skip;
        _owner = owner;
    }

    public Cutscene Cutscene { get; }

    private void Offer(Gui gui)
    {
        if (!Cutscene.CanSkip) return;
        if (_skip.Visible)
        {
            _left = ShowSeconds;
            return;
        }
        (_skip.Text, _skip.Visible, _left) = (_owner.SkipLabel, true, ShowSeconds);
        gui.SetFocus(_skip, visible: false);
    }

    public void Update(Gui gui, float seconds)
    {
        if (gui.Modals.Count == 0 || gui.Modals[^1] != this) return;
        if (_skip.Visible) _skip.Text = _owner.SkipLabel;
        if (_skip.Visible && (_left -= seconds) <= 0) _skip.Visible = false;
        if (gui.Focused is null) gui.SetFocus(Children[0], visible: false);
    }

    private sealed class Anything(CutsceneScreen screen) : Widget
    {
        public override bool Focusable => true;
        protected internal override bool HitTestVisible => true;
        protected override Vector2 MeasureCore(Gui gui, Vector2 available) => Vector2.Zero;
        protected internal override void OnPointerUp(Gui gui, Vector2 position, bool inside) => screen.Offer(gui);

        protected internal override bool OnKey(Gui gui, GuiKey key, bool shift)
        {
            screen.Offer(gui);
            return true;
        }
    }

    /// <summary>With the button focused, Cancel would only drop the focus.</summary>
    private sealed class SkipButton(CutsceneScreen screen) : Button
    {
        protected internal override bool OnKey(Gui gui, GuiKey key, bool shift)
        {
            if (key is GuiKey.Accept or GuiKey.Space or GuiKey.Cancel) screen.Cutscene.Skip();
            return true;
        }
    }
}

/// <summary>Covers the picture with the fade and the black bars, below every text.</summary>
internal sealed class CoverView(SceneStory story) : Widget
{
    protected override Vector2 MeasureCore(Gui gui, Vector2 available) => Vector2.Zero;

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        var (cutscenes, screen) = (story.Cutscenes, gui.ScreenSize);
        if (cutscenes.Bars > 0)
        {
            var bar = new Vector2(screen.X, MathF.Round(screen.Y * cutscenes.Bars));
            canvas.DrawRect(Vector2.Zero, bar, new(0, 0, 0, 1));
            canvas.DrawRect(new(0, screen.Y - bar.Y), bar, new(0, 0, 0, 1));
        }
        if (cutscenes.Cover > 0) canvas.DrawRect(Vector2.Zero, screen, new(cutscenes.FadeColor, cutscenes.Cover));
    }
}
