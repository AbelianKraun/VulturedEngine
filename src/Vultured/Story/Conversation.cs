using System.Numerics;

namespace Vultured;

public enum ConversationState { Speaking, Choosing, Over }

/// <summary>The line being said, with its text translated and its <c>{expressions}</c> filled in.</summary>
/// <param name="SpeakerId">The speaker of the dialogue, or null for a narrator.</param>
/// <param name="Speaker">The name to show, or "" for a narrator.</param>
/// <param name="Color">The speaker's colour, sRGB 0..1.</param>
/// <param name="Key">The key of the text in the translations.</param>
public sealed record SpokenLine(string? SpeakerId, string Speaker, Vector3 Color, string Text, string Key, DialogueLine Source);

/// <summary>An answer on offer. <c>Conversation.Choose</c> takes its place in the list.</summary>
public sealed record SpokenChoice(string Text, string Key, DialogueChoice Source);

/// <summary>
/// A conversation going on. The player advances it through the dialogue box; a script can do the same with
/// <see cref="Advance"/> and <see cref="Choose"/>, or go elsewhere with <see cref="GoTo"/>.
/// </summary>
public sealed class Conversation
{
    /// <summary>Steps without a line or a choice after which a dialogue is taken to go round in circles.</summary>
    private const int MaxSilentSteps = 1000;
    private const double AfterVoice = 0.4;

    private readonly Dialogues _dialogues;
    private readonly AppServices _app;
    private readonly StoryShots _shots;
    private readonly Func<string, DialogueValue> _read;
    private DialogueNode _node;
    private int _next;
    private int _turn;
    private double _shown;
    private double _age;
    private double _pause;
    private bool _silent;
    private StoryVoice? _voice;
    /// <summary>The last line that chose a camera, and its name.</summary>
    private (DialogueLine Line, string Shot)? _shot;

    internal Conversation(Dialogues dialogues, AppServices app, Scene scene, DialogueAsset asset, DialogueNode start, Node? owner, DialogueSettings settings)
    {
        (_dialogues, _app, _node, Asset, Owner, Settings) = (dialogues, app, start, asset, owner, settings);
        _shots = new(scene);
        _read = name => dialogues.Variables[name];
        CharactersPerSecond = settings.CharactersPerSecond;
        AutoAdvance = settings.AutoAdvance || settings.Presentation == DialoguePresentation.Subtitles;
    }

    public DialogueAsset Asset { get; }
    /// <summary>The node that talks: its scripts get the events, and its place is where the voices may come from.</summary>
    public Node? Owner { get; }
    public DialogueSettings Settings { get; }
    public ConversationState State { get; private set; }
    public bool IsOver => State == ConversationState.Over;

    /// <summary>The name of the dialogue's node being read.</summary>
    public string NodeName => _node.Name;
    /// <summary>The last line said. It stays while its choices are offered.</summary>
    public SpokenLine? Line { get; private set; }
    /// <summary>The answers on offer while <see cref="State"/> is Choosing, without the ones whose condition is false.</summary>
    public IReadOnlyList<SpokenChoice> Choices { get; private set; } = [];

    /// <summary>How fast the text of a line appears; zero shows it at once.</summary>
    public float CharactersPerSecond { get; set; }
    /// <summary>Goes on without the player, except at a choice.</summary>
    public bool AutoAdvance { get; set; }
    /// <summary>Holds the text, the voice and the automatic advance where they are.</summary>
    public bool Paused { get; set; }

    /// <summary>How many characters of <see cref="Line"/> the player sees.</summary>
    public int ShownCharacters => Line is null ? 0 : IsRevealed ? Line.Text.Length : (int)_shown;
    public bool IsRevealed => Line is null || _shown >= Line.Text.Length;

    /// <summary>Waits until the conversation is over: <c>await App.Dialogue.Start("Talk/guard.dialogue").Finished()</c>.</summary>
    public Task Finished() => _app.Until(() => IsOver);

    /// <summary>The cutscene this is a step of, whose player may skip it.</summary>
    internal Cutscene? Cutscene { get; set; }
    internal StoryVoice? Voice => _voice;

    internal void Begin() => Run(_node, 0);

    /// <summary>Says the line and the choices on the screen in another language, as far as the player had read.</summary>
    internal void Translate()
    {
        if (IsOver || Line is not { } line) return;
        var share = _shown / Math.Max(1, line.Text.Length);
        Line = Compose(line.Source);
        _shown = share * Line.Text.Length;
        if (Choices.Count > 0) Choices = [.. Choices.Select(choice => Compose(choice.Source))];
    }

    /// <summary>A rewind or a replay shows the past, so the player cannot work the conversation.</summary>
    internal bool IsHeld => _app.Time.IsHeld;

    internal TalkMoment Moment() => new(this, State, _node, _next, Line, Choices, _shown, _age, _shot, _app.Localization.Version);

    /// <summary>Stands where it was at a moment, also when it is over since. Nobody hears of it.</summary>
    internal void Show(TalkMoment moment)
    {
        _turn++;
        (State, _node, _next, Line, Choices) = (moment.State, moment.Node, moment.Next, moment.Line, moment.Choices);
        (_shown, _age, _pause) = (moment.Shown, moment.Age, 0);
        if (moment.Texts != _app.Localization.Version) Translate();
    }

    /// <summary>The voice waits while the past is shown.</summary>
    internal void HoldVoice() => _voice?.Pause(true);

    /// <summary>Goes on from what <see cref="Show"/> put back. The line is not spoken again: its time to be read counts instead.</summary>
    internal void Continue(TalkMoment moment)
    {
        Hush();
        if (moment.Shot == _shot) return;
        if (moment.Shot is { } shot) Show(shot.Line, shot.Shot);
        else _shots.End();
        _shot = moment.Shot;
    }

    /// <summary>It began after the moment the game goes on from.</summary>
    internal void Drop()
    {
        if (IsOver) return;
        State = ConversationState.Over;
        _turn++;
        Choices = [];
        Hush();
        _shots.End();
        _shot = null;
    }

    /// <summary>Shows the rest of the line, or goes on when all of it is there. It does nothing while a choice is on offer.</summary>
    public void Advance()
    {
        if (State != ConversationState.Speaking) return;
        if (!IsRevealed)
        {
            _shown = Line!.Text.Length;
            OfferChoices();
        }
        else Run(_node, _next);
    }

    /// <summary>Picks one of <see cref="Choices"/>.</summary>
    /// <exception cref="InvalidOperationException">No choice is on offer.</exception>
    public void Choose(int index)
    {
        if (State != ConversationState.Choosing) throw new InvalidOperationException("The conversation offers no choice now.");
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Choices.Count);
        var choice = Choices[index];
        Choices = [];
        State = ConversationState.Speaking;
        var turn = ++_turn;
        _dialogues.RaiseChosen(choice);
        if (turn != _turn || IsOver) return;
        if (choice.Source.Target is { } target) GoTo(target);
        else Run(_node, _next);
    }

    /// <summary>Goes on at the beginning of a node of the dialogue, or ends at <see cref="DialogueAsset.End"/>.</summary>
    /// <exception cref="ArgumentException">The dialogue has no such node.</exception>
    public void GoTo(string node)
    {
        if (IsOver) return;
        if (node == DialogueAsset.End) Stop();
        else Run(Asset.Node(node) ?? throw new ArgumentException($"Dialogue '{Asset.Name}' has no node '{node}'.", nameof(node)), 0);
    }

    /// <summary>
    /// Passes over the lines, running the actions between them, to the next choice or the end. Returns true when the
    /// conversation is over.
    /// </summary>
    public bool Skip()
    {
        if (State != ConversationState.Speaking) return IsOver;
        _silent = true;
        try { Run(_node, _next); }
        finally { _silent = false; }
        return IsOver;
    }

    /// <summary>Ends the conversation where it is.</summary>
    public void Stop() => Stop(quiet: false);

    /// <param name="quiet">Tells nobody.</param>
    internal void Stop(bool quiet)
    {
        if (IsOver) return;
        State = ConversationState.Over;
        _turn++;
        Choices = [];
        Hush();
        _shots.End();
        _shot = null;
        _dialogues.End(this, quiet);
    }

    private void Hush()
    {
        _voice?.Dispose();
        _voice = null;
    }

    private void Run(DialogueNode node, int index)
    {
        Hush();
        Choices = [];
        State = ConversationState.Speaking;
        var turn = ++_turn;
        for (var steps = 0; ; steps++)
        {
            if (steps > MaxSilentSteps)
            {
                _app.Problems.Report($"Dialogue '{Asset.Name}' goes round in circles at node '{node.Name}' without a line or a choice.", Owner, LogLevel.Error);
                Stop();
                return;
            }
            (_node, _next) = (node, index);
            if (index >= node.Steps.Count)
            {
                Stop();
                return;
            }
            var step = node.Steps[index];
            if (step is DialogueChoice)
            {
                if (OfferChoices()) return;
                index = AfterChoices(node, index);
                continue;
            }
            index++;
            if (!Asset.Holds(step, _read)) continue;
            _next = index;
            switch (step)
            {
                case DialogueLine line:
                    Line = Compose(line);
                    if (_silent)
                    {
                        // The last line passed over stays above the choice that stops the skip.
                        (_shown, _age) = (Line.Text.Length, 0);
                        continue;
                    }
                    Say(line);
                    return;
                case DialogueSet set:
                    try { _dialogues.Variables[set.Variable] = Asset.Evaluate(set.Value, _read); }
                    catch (ArgumentException error) { Report(step, error.Message); }
                    break;
                case DialogueEvent call: _dialogues.RaiseEvent(new(call.Name, Asset.Fill(call.Argument, _read), Owner)); break;
                case DialogueJump { Target: DialogueAsset.End }: Stop(); return;
                case DialogueJump jump:
                    if (Asset.Node(jump.Target) is not { } target)
                    {
                        Report(step, $"There is no node '{jump.Target}' to go to.");
                        Stop();
                        return;
                    }
                    (node, index) = (target, 0);
                    break;
            }
            // A script that heard of the step may have ended the conversation or taken it elsewhere.
            if (turn != _turn) return;
        }
    }

    private void Report(DialogueStep step, string message) =>
        _app.Problems.Report($"Dialogue '{Asset.Name}', line {step.Line}: {message}", Owner, LogLevel.Error);

    private static int AfterChoices(DialogueNode node, int index)
    {
        while (index < node.Steps.Count && node.Steps[index] is DialogueChoice) index++;
        return index;
    }

    /// <summary>Offers the choices that come next, if any holds.</summary>
    private bool OfferChoices()
    {
        if (_next >= _node.Steps.Count || _node.Steps[_next] is not DialogueChoice) return false;
        var after = AfterChoices(_node, _next);
        var choices = new List<SpokenChoice>();
        for (var index = _next; index < after; index++)
            if (_node.Steps[index] is DialogueChoice choice && Asset.Holds(choice, _read)) choices.Add(Compose(choice));
        if (choices.Count == 0) return false;
        _next = after;
        Choices = choices;
        State = ConversationState.Choosing;
        _dialogues.RaiseChoices(this);
        return true;
    }

    private SpokenChoice Compose(DialogueChoice choice)
    {
        var key = Asset.KeyOf(choice);
        return new(Asset.Fill(_dialogues.Say(key, choice.Text), _read), key, choice);
    }

    private SpokenLine Compose(DialogueLine line)
    {
        var speaker = Asset.Speaker(line.Speaker);
        var key = Asset.KeyOf(line);
        var name = speaker is null ? line.Speaker ?? "" : _dialogues.Say(Asset.KeyOf(speaker), speaker.Name);
        return new(line.Speaker, name, speaker?.Color ?? Vector3.One, Asset.Fill(_dialogues.Say(key, line.Text), _read), key, line);
    }

    private void Say(DialogueLine line)
    {
        (_shown, _age, _pause) = (CharactersPerSecond > 0 ? 0 : Line!.Text.Length, 0, 0);
        if (line.Shot is { } shot)
        {
            Show(line, shot);
            _shot = (line, shot);
        }
        if (line.Voice is { } voice) _voice = StoryVoice.Play(_app, voice, Settings.SpatialVoice ? Owner : null);
        var turn = _turn;
        _dialogues.RaiseLine(this);
        if (turn == _turn && IsRevealed) OfferChoices();
    }

    private void Show(DialogueLine line, string shot)
    {
        if (shot.Equals("none", StringComparison.OrdinalIgnoreCase)) _shots.End(line.Blend);
        else if (FindShot(_app.LoadedScene.Root, shot) is { } camera)
            _shots.Show(camera, line.Blend);
        else Report(line, $"The scene has no Virtual camera on a node called '{shot}', or with that ID.");
    }

    private static Node? FindShot(Node node, string name) => node.Components?.VirtualCamera is not null && (node.Name == name || node.Id.ToString() == name) ? node
        : node.Children.Select(child => FindShot(child, name)).FirstOrDefault(found => found is not null);

    internal void Update(float seconds)
    {
        _voice?.Pause(Paused || IsHeld);
        if (Paused || IsHeld || IsOver) return;
        _voice?.Update(seconds);
        if (State != ConversationState.Speaking || Line is not { } line) return;
        _age += seconds;
        if (!IsRevealed)
        {
            _shown = CharactersPerSecond > 0 ? _shown + seconds * CharactersPerSecond : line.Text.Length;
            if (!IsRevealed || OfferChoices()) return;
        }
        if (AutoAdvance && IsRevealed && LineIsOver(line)) Run(_node, _next);
    }

    private bool LineIsOver(SpokenLine line)
    {
        if (line.Source.Seconds is { } seconds) return _age >= seconds;
        if (_voice is null) return _age >= Subtitles.ReadingTime(line.Text);
        if (!_voice.IsFinished) return false;
        // A breath between two recordings.
        _pause = _pause == 0 ? _age : _pause;
        if (_age < _pause + AfterVoice) return false;
        return true;
    }
}
