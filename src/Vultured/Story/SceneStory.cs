using System.Numerics;
using Silk.NET.Input;
using Vultured.Animation;
using Vultured.Ui;

namespace Vultured;

/// <summary>What the dialogues, subtitles and cutscenes of one scene share: its services, its place in the GUI and its components.</summary>
internal sealed class SceneStory
{
    private readonly Func<ScriptSession?> _scripts;
    private readonly Panel _layer = new() { Background = false };
    private readonly PromptButton _prompt;
    /// <summary>The nodes whose conversation or cutscene began by itself since they appeared.</summary>
    private readonly HashSet<Node> _began = [], _played = [];
    private readonly HashSet<Node> _done = [];
    private readonly Dictionary<Node, (SubtitlesSettings Settings, SubtitlePlayback? Playback, double Clock, bool Failed)> _tracks = [];
    private readonly HashSet<object> _cursorUsers = [];
    private CursorMode? _cursor;
    private (Key Key, bool Down) _key;
    private bool _waitsForRelease;
    private int _texts;
    private (string? Control, string Say) _offer;

    public SceneStory(AppServices app, Scene scene, Func<ScriptSession?> scripts)
    {
        (App, Scene, _scripts) = (app, scene, scripts);
        Dialogue = new(this);
        Subtitles = new(this);
        Cutscenes = new(this);
        _layer.Add(new CoverView(this));
        _layer.Add(new SubtitleView(this));
        _prompt = _layer.Add(new PromptButton
        {
            HorizontalAlign = Align.Center, VerticalAlign = Align.End, Margin = new(0, 0, 0, 96), Visible = false,
        });
        _prompt.Clicked += () => Interact(_prompt.Node);
    }

    public AppServices App { get; }
    public Scene Scene { get; }
    public Dialogues Dialogue { get; }
    public Subtitles Subtitles { get; }
    public Cutscenes Cutscenes { get; }
    /// <summary>Null on a host without a screen, where only scripts work a conversation.</summary>
    public Gui? Gui => App.StoryGui;
    public float Bars => Cutscenes.Bars;

    public void Dispatch(StoryEvent raised) => _scripts()?.Dispatch(raised);

    /// <summary>The animator of a node, or of the model below it.</summary>
    public Animator? AnimatorOf(Node node) => App.GetAnimator(node) ?? node.Children.Select(AnimatorOf).FirstOrDefault(animator => animator is not null);

    /// <summary>Shows the pointer while <paramref name="user"/> is on the screen, for a game that hides it to look around.</summary>
    public void FreeCursor(object user)
    {
        if (!_cursorUsers.Add(user) || _cursorUsers.Count > 1) return;
        if (App.Input.Devices.Mouse is not { } mouse || mouse.Cursor.CursorMode == CursorMode.Normal) return;
        _cursor = mouse.Cursor.CursorMode;
        mouse.Cursor.CursorMode = CursorMode.Normal;
    }

    public void ReleaseCursor(object user)
    {
        if (!_cursorUsers.Remove(user) || _cursorUsers.Count > 0) return;
        if (_cursor is { } mode && App.Input.Devices.Mouse is { } mouse) mouse.Cursor.CursorMode = mode;
        _cursor = null;
    }

    /// <summary>Runs after the scripts' Update, before the camera director, so a shot shows in the frame that asks for it.</summary>
    /// <param name="nodes">The visible nodes with a component of this kit.</param>
    public void Update(Time time, IReadOnlyList<Node> nodes)
    {
        // Seen here rather than heard, since the script that asked for this first may be gone.
        if (_texts != App.Localization.Version)
        {
            _texts = App.Localization.Version;
            Dialogue.Refresh();
            Subtitles.Refresh();
        }
        // While a recording is shown nothing begins, ends or is forgotten.
        var seconds = App.Time.IsHeld ? 0 : time.UnscaledDelta;
        if (!App.Time.IsHeld) Follow(nodes, time.UnscaledDelta);
        else
        {
            _prompt.Visible = false;
            // Sounds play on, and their subtitles with them.
            for (var index = 0; index < nodes.Count; index++)
                if (nodes[index].Components?.Subtitles is { } subtitles) FollowTrack(nodes[index], subtitles, time.UnscaledDelta);
        }
        Cutscenes.Update(time.Delta, seconds);
        Dialogue.Update(seconds);
        Subtitles.Update(seconds);
        ShowLayer();
    }

    // ---- Rewinding ------------------------------------------------------------------------------------------------

    private Node[] _beganThen = [], _doneThen = [];

    /// <summary>The same object comes back while nothing about it changes.</summary>
    public StoryMoment Moment()
    {
        var now = new StoryMoment(Dialogue.Variables.Moment(), Dialogue.Moment(), Copy(_began, ref _beganThen), Copy(_done, ref _doneThen));
        return now == _moment ? _moment : _moment = now;

        static Node[] Copy(HashSet<Node> nodes, ref Node[] last)
        {
            var same = last.Length == nodes.Count;
            foreach (var node in last) same &= nodes.Contains(node);
            return same ? last : last = [.. nodes];
        }
    }

    private StoryMoment? _moment;

    public void Show(StoryMoment moment)
    {
        Dialogue.Variables.Return(moment.Variables);
        Dialogue.Show(moment.Talk);
    }

    /// <summary>The game goes on from a moment that <see cref="Show"/> put back.</summary>
    public void Continue(StoryMoment moment, StoryMoment? present)
    {
        Dialogue.Continue(moment.Talk, present?.Talk);
        _began.Clear();
        _began.UnionWith(moment.Began);
        _done.Clear();
        _done.UnionWith(moment.Done);
    }

    private void ShowLayer()
    {
        if (Gui is not { } gui) return;
        var used = Cutscenes.Covers || Subtitles.Shown.Count > 0 || _prompt.Visible;
        var children = gui.Root.Children;
        if (_layer.Parent == gui.Root && (!used || children[^1] != _layer)) gui.Root.Remove(_layer);
        // In front of what the game has in the GUI, also of what it adds later.
        if (used && _layer.Parent is null) gui.Root.Add(_layer);
    }

    private void Follow(IReadOnlyList<Node> nodes, float seconds)
    {
        // No closures in this method: it runs in every frame.
        foreach (var node in _began) if (!nodes.Contains(node)) _began.Remove(node);
        foreach (var node in _played) if (!nodes.Contains(node)) _played.Remove(node);
        foreach (var node in _tracks.Keys)
            if (!nodes.Contains(node)) Forget(node);

        Node? near = null;
        var nearest = float.PositiveInfinity;
        for (var index = 0; index < nodes.Count; index++)
        {
            var node = nodes[index];
            if (node.Components is not { } components) continue;
            if (components.Subtitles is { } subtitles) FollowTrack(node, subtitles, seconds);
            if (components.Cutscene is { PlayOnStart: true } && Cutscenes.Current is null && _played.Add(node)) Play(node);
            if (components.Dialogue is not { } dialogue) continue;
            if (dialogue.Trigger == DialogueTrigger.Appear)
            {
                if (Dialogue.Current is not null || _began.Contains(node) || _done.Contains(node)) continue;
                _began.Add(node);
                Begin(node, dialogue);
            }
            else if (dialogue.Trigger == DialogueTrigger.Interact && !_done.Contains(node))
            {
                var actor = dialogue.ActorNode is { } id ? ElectricArcState.ResolveNode(Scene.Root, id)?.WorldMatrix.Translation : null;
                var distance = Vector3.Distance(actor ?? Scene.MainCamera.Position, node.WorldMatrix.Translation);
                if (distance <= dialogue.Distance && distance < nearest) (near, nearest) = (node, distance);
            }
        }
        Offer(near);
    }

    private void Begin(Node node, DialogueSettings settings)
    {
        if (settings.Once) _done.Add(node);
        Try(node, () => Dialogue.Start(node));
    }

    private void Play(Node node) => Try(node, () => Cutscenes.Play(node));

    private void Try(Node node, Action start)
    {
        try { start(); }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or KeyNotFoundException or UnauthorizedAccessException)
        {
            App.Problems.Report(error.Message, node, LogLevel.Error);
            // Trying again every time the player presses the key would say the same.
            _done.Add(node);
        }
    }

    /// <summary>Shows the button of the nearest node the player can talk to, and starts it on its key or action.</summary>
    private void Offer(Node? node)
    {
        var busy = Dialogue.Current is not null || Cutscenes.Current is not null || Gui is { } gui && gui.Modals.Count > 0;
        var settings = node?.Components?.Dialogue;
        var action = settings?.Action is { Length: > 0 } name ? App.Input.Find(name) : null;
        var key = settings is null || action is not null ? Key.Unknown : settings.Key;
        var down = key != Key.Unknown && App.InputBindings.IsDown(key);
        var pressed = action?.Pressed == true || down && _key == (key, false);
        _key = (key, down);
        if (busy)
        {
            // The press that ends a conversation must not begin the next one.
            _waitsForRelease = true;
            _prompt.Visible = false;
            return;
        }
        if (node is null || settings is null)
        {
            _prompt.Visible = false;
            return;
        }
        var say = Dialogue.Say(settings.PromptKey, settings.Prompt);
        var control = App.Input.ActiveDevice == InputDeviceKind.Touch ? null
            : action is null ? key == Key.Unknown ? null : key.ToString() : App.Input.Prompt(action.Name)?.Text;
        if (_offer != (control, say))
        {
            _offer = (control, say);
            _prompt.Text = control is null ? say : $"[{control}]  {say}";
        }
        (_prompt.Node, _prompt.Visible) = (node, say.Length > 0);
        if (_waitsForRelease) _waitsForRelease = down || action?.Held == true || pressed;
        else if (pressed && Gui?.WantsKeyboard != true) Interact(node);
    }

    private void Interact(Node? node)
    {
        if (node?.Components?.Dialogue is not { } settings || Dialogue.Current is not null) return;
        _prompt.Visible = false;
        Begin(node, settings);
    }

    private void FollowTrack(Node node, SubtitlesSettings settings, float seconds)
    {
        _tracks.TryGetValue(node, out var entry);
        if (entry.Settings != settings)
        {
            Forget(node);
            entry = (settings, null, 0, false);
        }
        if (entry.Failed || settings.Track is not { Length: > 0 } track || App.GetAudioSource(node) is not { IsPlaying: true } source)
        {
            entry.Playback?.Stop();
            _tracks[node] = (settings, null, 0, entry.Failed);
            return;
        }
        if (entry.Playback is null)
            try
            {
                entry.Playback = Subtitles.Add(new(Subtitles, Subtitles.Load(track)) { Speaker = settings.Speaker ?? "", Color = settings.Color, Driven = true });
            }
            catch (Exception error) when (error is IOException or InvalidDataException or KeyNotFoundException or UnauthorizedAccessException)
            {
                App.Problems.Report($"The subtitles '{track}' cannot be shown. {error.Message}", node);
                _tracks[node] = (settings, null, 0, true);
                return;
            }
        else entry.Clock += seconds * source.Pitch;
        var (position, length) = App.SceneAudio!.Clock(node);
        // A sound in memory does not say where it is, so it is counted.
        if (position is { } known) entry.Clock = known;
        else if (source.Loop && length > 0) entry.Clock %= length;
        entry.Playback.Time = entry.Clock - settings.Delay;
        entry.Playback.Muted = settings.Distance > 0 && Vector3.Distance(Scene.MainCamera.Position, node.WorldMatrix.Translation) > settings.Distance;
        _tracks[node] = entry;
    }

    private void Forget(Node node)
    {
        if (_tracks.Remove(node, out var entry)) entry.Playback?.Stop();
    }

    /// <summary>The scene ends.</summary>
    public void Close()
    {
        Cutscenes.Close();
        Dialogue.Close();
        Subtitles.Clear();
        foreach (var user in _cursorUsers.ToArray()) ReleaseCursor(user);
        if (_layer.Parent is Container parent) parent.Remove(_layer);
    }

    /// <summary>The button that offers a talk. It takes no focus, so that the arrow keys of the game never land on it.</summary>
    private sealed class PromptButton : Vultured.Ui.Button
    {
        public Node? Node { get; set; }
        public override bool Focusable => false;

        protected internal override void Draw(Gui gui, IGuiCanvas canvas)
        {
            // It has no place yet in the frame that adds it.
            if (Bounds.Width > 0) base.Draw(gui, canvas);
        }
    }
}
