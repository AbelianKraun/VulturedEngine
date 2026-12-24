using System.Numerics;
using Vultured.Ui;

namespace Vultured;

/// <summary>
/// The conversations of a scene, as <c>App.Dialogue</c>. One goes on at a time: starting another ends it. The player reads
/// it in a <see cref="DialogueBox"/>, which a game restyles through <see cref="BoxBuilt"/> or replaces by turning
/// <see cref="ShowBox"/> off and drawing <see cref="Current"/> itself.
/// </summary>
public sealed class Dialogues
{
    private readonly SceneStory _story;
    private readonly Dictionary<string, DialogueAsset> _assets = new(StringComparer.Ordinal);
    private readonly ScriptEvent<Conversation> _started = new(), _line = new(), _choices = new(), _ended = new();
    private readonly ScriptEvent<SpokenChoice> _chosen = new();
    private readonly ScriptEvent<StoryEvent> _event = new();
    private readonly ScriptEvent<DialogueBox> _built = new();
    private DialogueBox? _box;
    private Subtitle? _subtitle;
    private SpokenLine? _subtitled;
    /// <summary>A conversation that is over by now, while the past in which it goes on is shown.</summary>
    private Conversation? _revived;

    internal Dialogues(SceneStory story)
    {
        _story = story;
        // A host without saves, such as a test of one component, keeps the variables as long as the scene.
        var own = new SaveSection([]);
        Variables = new(() => story.App.SaveStore?.Data ?? own);
    }

    /// <summary>The variables of the conditions and actions, saved with the game.</summary>
    public DialogueVariables Variables { get; }

    /// <summary>The conversation going on, or null.</summary>
    public Conversation? Current { get; private set; }

    /// <summary>Shows the ready-made box for conversations that ask for one.</summary>
    public bool ShowBox { get; set; } = true;

    /// <summary>
    /// Every text of dialogues, subtitles and cutscenes has a key, and shows as <see cref="AppServices.Localization"/> has it,
    /// or as written in the project when no table does. This looks the texts up elsewhere instead: it gets the key and the
    /// text as written, and gives the one to show.
    /// </summary>
    public Func<string, string, string>? Translate { get; set; }

    internal string Say(string key, string text) => Translate is { } own ? own(key, text) : _story.App.Localization.Raw(key) ?? text;

    /// <summary>The language changed.</summary>
    internal void Refresh()
    {
        if (Current is not { } talk) return;
        talk.Translate();
        if (_subtitle is not null && talk.Line is { } line) (_subtitle.Text, _subtitle.Speaker) = (line.Text, line.Speaker);
    }

    public event Action<Conversation> Started { add => _started.Add(value); remove => _started.Remove(value); }
    /// <summary>A line began; <see cref="Conversation.Line"/> has it.</summary>
    public event Action<Conversation> LineStarted { add => _line.Add(value); remove => _line.Remove(value); }
    /// <summary>Choices are on offer; <see cref="Conversation.Choices"/> has them.</summary>
    public event Action<Conversation> ChoicesShown { add => _choices.Add(value); remove => _choices.Remove(value); }
    public event Action<SpokenChoice> Chosen { add => _chosen.Add(value); remove => _chosen.Remove(value); }
    /// <summary>A <c>do</c> step ran. The scripts of the node that talks get the same as <see cref="Behaviour.OnStoryEvent"/>, before.</summary>
    public event Action<StoryEvent> EventRaised { add => _event.Add(value); remove => _event.Remove(value); }
    /// <summary>The conversation is over. One that a handler starts gives way when this one ended for another.</summary>
    public event Action<Conversation> Ended { add => _ended.Add(value); remove => _ended.Remove(value); }
    /// <summary>The box was made for a conversation: change its widgets, size and skin here.</summary>
    public event Action<DialogueBox> BoxBuilt { add => _built.Add(value); remove => _built.Remove(value); }

    /// <summary>Makes a dialogue that a script wrote or built available under a name, as if it were a file.</summary>
    public void Register(string name, DialogueAsset asset)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(asset);
        _assets[name] = asset;
    }

    /// <summary>The dialogue of a .dialogue file under Assets, or one that <see cref="Register"/> named.</summary>
    /// <exception cref="InvalidDataException">The file has a line that is none of the known kinds.</exception>
    /// <exception cref="IOException">There is no such file.</exception>
    public DialogueAsset Load(string asset)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(asset);
        if (_assets.TryGetValue(asset, out var known)) return known;
        using var reader = new StreamReader(_story.App.OpenAsset(asset));
        return _assets[asset] = DialogueAsset.Parse(reader.ReadToEnd(), NameOf(asset));
    }

    /// <summary>The first part of the keys of a file's texts: its path without the extension.</summary>
    public static string NameOf(string asset) =>
        asset.EndsWith(DialogueAsset.Extension, StringComparison.OrdinalIgnoreCase) ? asset[..^DialogueAsset.Extension.Length] : asset;

    /// <summary>Starts a conversation from a .dialogue file, or a name given to <see cref="Register"/>.</summary>
    /// <param name="at">The node of the dialogue to begin at; null for the first.</param>
    /// <param name="owner">The scene node that talks.</param>
    public Conversation Start(string asset, string? at = null, Node? owner = null, DialogueSettings? settings = null) => Start(Load(asset), at, owner, settings);

    /// <summary>Starts the conversation of a node's Dialogue component.</summary>
    /// <exception cref="ArgumentException">The node has no Dialogue component with a file, or the file has no node to start at.</exception>
    public Conversation Start(Node owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (owner.Components?.Dialogue is not { Asset: { Length: > 0 } asset } settings)
            throw new ArgumentException($"Node '{owner.Name}' has no Dialogue component with a dialogue file.", nameof(owner));
        return Start(Load(asset), settings.StartAt, owner, settings);
    }

    /// <exception cref="ArgumentException">A setting is out of range, or the dialogue has no such node.</exception>
    public Conversation Start(DialogueAsset asset, string? at = null, Node? owner = null, DialogueSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(asset);
        settings ??= new();
        settings.Validate();
        if (string.IsNullOrEmpty(at)) at = null;
        var start = at is null ? asset.Nodes.FirstOrDefault() : asset.Node(at);
        if (start is null) throw new ArgumentException(at is null ? $"Dialogue '{asset.Name}' is empty." : $"Dialogue '{asset.Name}' has no node '{at}'.");
        End();
        Variables.Declare(asset);
        var conversation = Current = new(this, _story.App, _story.Scene, asset, start, owner, settings);
        _started.Raise(conversation);
        // A script that heard of it may have started another.
        if (Current == conversation && !conversation.IsOver) conversation.Begin();
        return conversation;
    }

    /// <summary>Ends the conversation going on, if any.</summary>
    public void Stop() => Current?.Stop();

    internal void RaiseLine(Conversation conversation)
    {
        ShowSubtitle(conversation);
        SyncBox();
        _line.Raise(conversation);
    }

    private void ShowSubtitle(Conversation? conversation)
    {
        _subtitle?.Hide();
        (_subtitle, _subtitled) = (null, conversation?.Line);
        if (conversation is not { Settings.Presentation: DialoguePresentation.Subtitles, Line: { } line }) return;
        _subtitle = _story.Subtitles.Show(line.Text, float.PositiveInfinity, line.Speaker, line.Color);
        // Without a voice the text is all there is of the line, so the player's setting does not hide it.
        _subtitle.Always = line.Source.Voice is null;
    }

    /// <summary>The conversation going on, for a recorder. One of a cutscene stays with it, and cutscenes do not go back.</summary>
    internal TalkMoment? Moment() => Current is { Cutscene: null } talk ? talk.Moment() : null;

    /// <summary>Shows the conversation of a moment, or none. The one of now only steps aside until <see cref="Continue"/>.</summary>
    internal void Show(TalkMoment? moment)
    {
        if (Current?.Cutscene is not null) return;
        if (Current != moment?.Talk)
        {
            if (_revived is not null) _revived.Drop();
            else Current?.HoldVoice();
            _revived = moment?.Talk is { IsOver: true } over ? over : null;
        }
        Current = moment?.Talk;
        moment?.Talk.Show(moment);
        if (Current?.Line != _subtitled) ShowSubtitle(Current);
        SyncBox();
    }

    /// <summary>The game goes on from a moment that <see cref="Show"/> put back.</summary>
    /// <param name="present">Where the conversation stood when the game was stopped.</param>
    internal void Continue(TalkMoment? moment, TalkMoment? present)
    {
        _revived = null;
        if (present?.Talk is { } later && later != Current) later.Drop();
        if (moment is not null && Current == moment.Talk) Current.Continue(moment);
    }

    internal void RaiseChoices(Conversation conversation)
    {
        SyncBox();
        _choices.Raise(conversation);
    }

    internal void RaiseChosen(SpokenChoice choice) => _chosen.Raise(choice);

    internal void RaiseEvent(StoryEvent raised)
    {
        _story.Dispatch(raised);
        _event.Raise(raised);
    }

    /// <summary>Ends the conversation going on, and any that a handler of <see cref="Ended"/> starts instead.</summary>
    private void End()
    {
        Current?.Stop();
        while (Current is { } another) another.Stop(quiet: true);
    }

    internal void End(Conversation conversation, bool quiet)
    {
        if (Current == conversation) Current = null;
        ShowSubtitle(null);
        SyncBox();
        if (!quiet) _ended.Raise(conversation);
    }

    /// <summary>The box on the screen, or null.</summary>
    public DialogueBox? Box => _box;

    private bool WantsBox => ShowBox && Current is { } talk && (talk.Settings.Presentation == DialoguePresentation.Box
        || talk.Settings.Presentation == DialoguePresentation.Subtitles && talk.State == ConversationState.Choosing);

    /// <summary>Opens, fills or closes the box to match the conversation.</summary>
    private void SyncBox()
    {
        if (_story.Gui is not { } gui) return;
        if (_box is { } old && (!WantsBox || old.Conversation != Current))
        {
            _box = null;
            gui.CloseModal(old);
            _story.ReleaseCursor(old);
        }
        if (!WantsBox) return;
        if (_box is null)
        {
            _box = new(Current!);
            _built.Raise(_box);
            _story.FreeCursor(_box);
            gui.ShowModal(_box);
        }
        _box.Refresh(gui);
    }

    internal void Update(float seconds)
    {
        if (Current is not { } conversation) return;
        SyncBox();
        // The settings menu, or a dialog of the game, over the box.
        var covered = _box is not null && _story.Gui is { } gui && gui.Modals.Count > 0 && gui.Modals[^1] != _box;
        if (_box is not null) _box.Visible = !_story.Gui!.OnlyDialogs;
        if (!covered) conversation.Update(seconds);
        if (_box is not null && _story.Gui is { } shown) _box.Refresh(shown);
    }

    /// <summary>The scene ends.</summary>
    internal void Close()
    {
        End();
        if (_box is not null && _story.Gui is { } gui) gui.CloseModal(_box);
        _box = null;
    }
}
