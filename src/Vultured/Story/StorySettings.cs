using System.Numerics;
using Silk.NET.Input;
using Vultured.Animation;

namespace Vultured;

/// <summary>What starts a Dialogue component's conversation.</summary>
public enum DialogueTrigger
{
    /// <summary>Only a script or a cutscene.</summary>
    Script,
    /// <summary>The start of the scene, or the moment the node appears in it.</summary>
    Appear,
    /// <summary>The player, by a key, an action or the button on the screen, from within a distance.</summary>
    Interact,
}

/// <summary>Where the lines of a conversation show.</summary>
public enum DialoguePresentation
{
    /// <summary>In the dialogue box, which holds the game's input until the conversation ends.</summary>
    Box,
    /// <summary>As subtitles that go on by themselves while the game plays. Choices still open the box.</summary>
    Subtitles,
    /// <summary>Nowhere: a script reads <see cref="Dialogues.Current"/> and draws them.</summary>
    Script,
}

public enum DialogueBoxPlace { Bottom, Top }

/// <summary>
/// The Dialogue component: a conversation that a node can have. <c>App.Dialogue.Start(node)</c> starts it from a script,
/// and the events of the dialogue reach the node's scripts as <see cref="Behaviour.OnStoryEvent"/>.
/// </summary>
public sealed record DialogueSettings
{
    /// <summary>The .dialogue file under Assets.</summary>
    public string? Asset { get; init; }
    /// <summary>The node of the dialogue to begin at; null for the first.</summary>
    public string? StartAt { get; init; }
    public DialogueTrigger Trigger { get; init; }
    /// <summary>Metres between the node and the player within which Interact works.</summary>
    public float Distance { get; init; } = 2.5f;
    /// <summary>The ID of the player's node for <see cref="Distance"/>; null measures from the main camera.</summary>
    public string? ActorNode { get; init; }
    /// <summary>The input action that starts it, when the project has one of this name.</summary>
    public string? Action { get; init; } = "Interact";
    /// <summary>The key that starts it while the project has no such action. Unknown for none.</summary>
    public Key Key { get; init; } = Key.E;
    /// <summary>What the button on the screen says.</summary>
    public string Prompt { get; init; } = "Talk";
    /// <summary>The key of <see cref="Prompt"/> in the translations.</summary>
    public string PromptKey { get; init; } = "dialogue.prompt";
    /// <summary>Starts by itself or by the player only one time until the scene ends.</summary>
    public bool Once { get; init; }
    public DialoguePresentation Presentation { get; init; }
    /// <summary>How fast the text appears; zero shows it at once.</summary>
    public float CharactersPerSecond { get; init; } = 45;
    /// <summary>Goes on by itself after the voice, or after the time it takes to read the line.</summary>
    public bool AutoAdvance { get; init; }
    public DialogueBoxPlace Place { get; init; }
    /// <summary>The widest the box gets, in logical units.</summary>
    public float BoxWidth { get; init; } = 760;
    /// <summary>Plays the voices at the node instead of in the listener's ears.</summary>
    public bool SpatialVoice { get; init; }

    /// <exception cref="ArgumentException">A value is out of range; the message says which.</exception>
    public void Validate()
    {
        if (!Enum.IsDefined(Trigger) || !Enum.IsDefined(Presentation) || !Enum.IsDefined(Place)) throw new ArgumentException("Choose a trigger, a presentation and a place.");
        if (!Enum.IsDefined(Key)) throw new ArgumentException("Choose a key.");
        if (!(Distance >= 0) || !float.IsFinite(Distance)) throw new ArgumentException("Distance must be zero or positive.");
        if (!(CharactersPerSecond is >= 0 and <= 1000)) throw new ArgumentException("Characters per second must be within 0–1000.");
        if (!(BoxWidth is >= 160 and <= 4096)) throw new ArgumentException("Box width must be within 160–4096.");
        if (ActorNode is not null && !Guid.TryParse(ActorNode, out _)) throw new ArgumentException($"'{ActorNode}' is not the ID of a node.");
        if (Prompt is null || PromptKey is null) throw new ArgumentException("The prompt and its key cannot be null.");
    }
}

/// <summary>
/// The Subtitles component: shows a track of subtitles (.srt or .vtt) in time with the node's Audio source. A script shows
/// others with <c>App.Subtitles</c>.
/// </summary>
public sealed record SubtitlesSettings
{
    /// <summary>The .srt or .vtt file under Assets.</summary>
    public string? Track { get; init; }
    /// <summary>Who talks in the cues that name nobody.</summary>
    public string? Speaker { get; init; }
    /// <summary>The speaker's colour, sRGB 0..1.</summary>
    public Vector3 Color { get; init; } = Vector3.One;
    /// <summary>Metres from the main camera beyond which they are hidden. Zero shows them everywhere.</summary>
    public float Distance { get; init; }
    /// <summary>Seconds to show the cues later than the file says, or earlier when negative.</summary>
    public float Delay { get; init; }

    /// <exception cref="ArgumentException">A value is out of range; the message says which.</exception>
    public void Validate()
    {
        if (!(Distance >= 0) || !float.IsFinite(Distance)) throw new ArgumentException("Distance must be zero or positive.");
        if (!float.IsFinite(Delay)) throw new ArgumentException("Delay must be a finite number.");
        if (Color != Vector3.Clamp(Color, Vector3.Zero, Vector3.One)) throw new ArgumentException("Color must be within 0–1.");
    }
}

/// <summary>What a step of a cutscene does.</summary>
public enum CutsceneAction
{
    /// <summary>Shows the Virtual camera on <see cref="CutsceneStep.TargetNode"/>, blending over the seconds; zero cuts. Without a node it returns to the game's camera.</summary>
    Shot,
    /// <summary>Moves a node, such as one with a Virtual camera, to the place of <see cref="CutsceneStep.ToNode"/>.</summary>
    Move,
    /// <summary>Plays a clip or a state of the node's Animator, faded in over the seconds.</summary>
    Animate,
    Wait,
    /// <summary>Says a line, shown as a subtitle.</summary>
    Line,
    /// <summary>Holds a conversation from a .dialogue file, or the one of the node's Dialogue component.</summary>
    Dialogue,
    /// <summary>Covers the picture with a colour, or uncovers it.</summary>
    Fade,
    /// <summary>Calls <see cref="Behaviour.OnStoryEvent"/> on the node's scripts.</summary>
    Call,
    /// <summary>Sets a parameter of the node's animator controller, such as a trigger, and waits until it is in <see cref="CutsceneStep.State"/>.</summary>
    Parameter,
}

/// <summary>One step of a cutscene. Each action uses some of the fields.</summary>
public sealed record CutsceneStep
{
    public CutsceneAction Action { get; init; } = CutsceneAction.Wait;
    /// <summary>How long the step takes. For a line, zero uses the voice or the time it takes to read.</summary>
    public float Seconds { get; init; } = 1;
    /// <summary>The next step begins after this one; without it, both run together.</summary>
    public bool WaitForEnd { get; init; } = true;
    /// <summary>The ID of the node the step is about; null for the node of the cutscene.</summary>
    public string? TargetNode { get; init; }
    /// <summary>The ID of the node whose position and rotation Move reaches.</summary>
    public string? ToNode { get; init; }
    public EaseType Ease { get; init; } = EaseType.SineInOut;
    /// <summary>The name of the clip or state for Animate.</summary>
    public string? Clip { get; init; }
    /// <summary>The .dialogue file for Dialogue.</summary>
    public string? Dialogue { get; init; }
    /// <summary>The node of that dialogue to begin at; null for the first.</summary>
    public string? StartAt { get; init; }
    public string? Speaker { get; init; }
    public string? Text { get; init; }
    /// <summary>The key of <see cref="Text"/> in the translations, and with <c>.speaker</c> after it that of <see cref="Speaker"/>; null shows both as they are.</summary>
    public string? Key { get; init; }
    /// <summary>The recording of a line under Assets.</summary>
    public string? Voice { get; init; }
    /// <summary>How much of the picture Fade covers in the end: 1 is all of it.</summary>
    public float Cover { get; init; } = 1;
    /// <summary>The colour of Fade, or of the speaker of a line; sRGB 0..1.</summary>
    public Vector3 Color { get; init; }
    /// <summary>The name of the event for Call.</summary>
    public string? Event { get; init; }
    public string? Argument { get; init; }
    /// <summary>The name of the controller's parameter for Parameter. Null only waits for the state.</summary>
    public string? Parameter { get; init; }
    /// <summary>What <see cref="Parameter"/> becomes, such as <c>1.5</c> or <c>false</c>. A trigger needs none, and a bool becomes true without one.</summary>
    public string? Value { get; init; }
    /// <summary>The state Parameter waits for; null goes on at once.</summary>
    public string? State { get; init; }
}

/// <summary>The Cutscene component: a list of steps. <c>App.Cutscenes.Play(node)</c> plays it from a script.</summary>
public sealed record CutsceneSettings
{
    public CutsceneStep[] Steps { get; init; } = [];
    /// <summary>Plays when the scene starts, or when the node appears in it.</summary>
    public bool PlayOnStart { get; init; }
    /// <summary>The player can skip it: a key, a button or a tap shows Skip, and a second one skips.</summary>
    public bool Skippable { get; init; } = true;
    /// <summary>The game gets no input while it plays.</summary>
    public bool BlockInput { get; init; } = true;
    /// <summary>The share of the picture's height that each of the two black bars covers.</summary>
    public float Letterbox { get; init; } = 0.1f;

    /// <exception cref="ArgumentException">A value is out of range; the message names the step.</exception>
    public void Validate()
    {
        if (Steps is null) throw new ArgumentException("The steps cannot be null.");
        if (!(Letterbox is >= 0 and <= 0.4f)) throw new ArgumentException("Letterbox must be within 0–0.4.");
        for (var index = 0; index < Steps.Length; index++)
        {
            var step = Steps[index] ?? throw new ArgumentException($"Step {index + 1} is null.");
            if (!Enum.IsDefined(step.Action) || !Enum.IsDefined(step.Ease)) throw new ArgumentException($"Step {index + 1}: choose an action and a curve.");
            if (!(step.Seconds >= 0) || !float.IsFinite(step.Seconds)) throw new ArgumentException($"Step {index + 1}: seconds must be zero or positive.");
            if (!(step.Cover is >= 0 and <= 1)) throw new ArgumentException($"Step {index + 1}: cover must be within 0–1.");
            if (step.Color != Vector3.Clamp(step.Color, Vector3.Zero, Vector3.One)) throw new ArgumentException($"Step {index + 1}: color must be within 0–1.");
            foreach (var id in new[] { step.TargetNode, step.ToNode })
                if (id is not null && !Guid.TryParse(id, out _)) throw new ArgumentException($"Step {index + 1}: '{id}' is not the ID of a node.");
        }
    }
}

/// <summary>A call from a dialogue's <c>do</c> step or a cutscene's Call step.</summary>
/// <param name="Node">The node whose scripts get it: the owner of the dialogue or cutscene, or the one the step names.</param>
public sealed record StoryEvent(string Name, string Argument, Node? Node);
