# Dialogue, subtitles and cutscenes

A **.dialogue** file holds a conversation: lines, choices, conditions and variables. The **Dialogue** component gives it to a node, `App.Dialogue` runs it from scripts, and a ready-made box shows it. **Subtitles** show text in time with any sound, and a **Cutscene** is a list of steps that the player can skip.

The **ui** scene of the Sandbox has an example: press 0 to walk up to the guard, E to talk to him, 8 for a cutscene and 9 for a sound with subtitles. The script is `samples/Sandbox/Scenes/BridgeStation.cs`.

## Write a conversation

Create one with **New → Dialogue** in the asset browser, or write the file by hand:

```text
// Lines that start with // are notes.
speaker guard "Night guard" #ffc857
speaker you "You" #8fd3ff
var coins = 3
var paid = false

:: start
if paid -> friend
guard: Halt! Who goes there? [voice: Audio/halt.ogg, shot: Guard close-up]
you: A traveller with {coins} coins.
* Pay two coins. -> pay [if: coins >= 2]
* Walk away. -> end

:: pay
set coins = coins - 2
set paid = true
do open_gate
guard: Go on, then.

:: friend
: The guard nods.
```

| Line | Meaning |
| --- | --- |
| `speaker id "Name" #rrggbb` | Someone who talks, with the colour of the name |
| `var name = value` | A variable and its first value: a number, `true`, `false` or a text in quotes |
| `:: name` | Starts a node. The first one begins the conversation. The editor adds `@ x, y`, its place in the graph |
| `id: text` | A line of that speaker. `{expression}` shows a value; write `{{` for a brace |
| `: text` | A line that nobody says |
| `* text -> node` | A choice. Choices in a row show together, below the last line. Without `-> node` the talk goes on after them |
| `set name = expression` | Changes a variable |
| `do event argument` | Raises an event for scripts |
| `if condition -> node` | Goes to the node when the condition holds |
| `-> node`, `-> end` | Goes to the node, or ends the talk. A node without either ends it too |

Settings go in brackets at the end of a line:

| Setting | On | Meaning |
| --- | --- | --- |
| `if: condition` | Lines, choices, `set`, `do`, `->` | Leaves it out unless the condition holds |
| `voice: file` | Lines | A sound under `Assets`, played on the **Voice** bus |
| `shot: node` | Lines | The name or ID of a node with a **Virtual camera** to show. It stays for the lines after it; `none` returns to the game's camera |
| `blend: seconds` | Lines | How long the camera takes to get there. Without it, the picture cuts |
| `time: seconds` | Lines | How long the line stays when the talk goes on by itself |
| `key: name` | Speakers, lines, choices | The key of the text, see [Translate the texts](#translate-the-texts) |

Expressions have `+ - * /`, `== != < <= > >=`, `and`, `or`, `not` and parentheses. Put `\` before a bracket, a comma or an arrow that belongs to the text, and write `\n` for a new line.

A camera that only talks and cutscenes should show can stay disabled in the scene: it is enabled while it is on.

## Start it

Add a **Dialogue** component and choose the file. **Starts** says when: from a **Script**, when the node appears, or **Interact**, which shows a button when the player is near. Interact uses the [input action](INPUT.md) named in the component, or its key when the project has no such action.

**Shown as** chooses the box, which holds the game's input, or subtitles that go on by themselves while the game continues.

```csharp
public sealed class Guard : Behaviour
{
    public override void Start() => App.Dialogue.Ended += _ => Log.Info($"{App.Dialogue.Variables["coins"]} coins left");

    // "do open_gate" in the dialogue of this node.
    public override void OnStoryEvent(StoryEvent raised)
    {
        if (raised.Name == "open_gate") Scene.Root.Find("Gate")!.Visible = false;
    }

    public async Task Talk()
    {
        await App.Dialogue.Start(Node).Finished();
        App.Subtitles.Show("The gate is open.");
    }
}
```

- `App.Dialogue.Start("Story/guard.dialogue", at: "pay")` starts a file without a component. `DialogueAsset.Parse(text)` makes one from a string, and `Register(name, asset)` gives it a name.
- `App.Dialogue.Current` is the running `Conversation`: `Line`, `Choices`, `Advance()`, `Choose(index)`, `GoTo(node)`, `Skip()`, `Stop()`, `Paused`, `AutoAdvance`. One runs at a time.
- `Started`, `LineStarted`, `ChoicesShown`, `Chosen`, `EventRaised` and `Ended` report what happens. `OnStoryEvent` reaches only the scripts of the node that talks; `App.Dialogue.EventRaised` reports every event.

## Variables and saves

`App.Dialogue.Variables["coins"]` reads and sets a variable, `Changed` reports it, `Reset(name)` and `Clear()` go back to the first values. All dialogues share them, so two files that declare `coins` mean the same one. [Save games](SAVES.md) hold them without a script.

## The dialogue box

The first press of **Enter**, **Space**, **A**, the mouse or a finger shows the whole line and the next one goes on. Choices take the arrow keys, the D-pad, the numbers 1 to 9, a click or a touch. The box follows the theme, text size and contrast of the [player options](PLAYER_SETTINGS.md).

`BoxBuilt` hands you the box each time one opens:

```csharp
App.Dialogue.BoxBuilt += box =>
{
    box.Skin = wood;
    box.Text.FontSize = 24;
    box.Column.Add(portrait);
};
```

To draw your own, set `App.Dialogue.ShowBox = false`, or **Shown as** to **Script** on the component. Read `Current.Line`, cut its text at `ShownCharacters`, and call `Advance` and `Choose`.

## Subtitles

A talk with **Shown as** set to **Subtitles** shows its lines here. A line without a voice shows even when the player turned subtitles off, because nothing else says it.

Other sounds take an `.srt` or `.vtt` file. No dialogue is needed:

- Add a **Subtitles** component to a node with an **Audio source**. The track follows the sound, also when it loops, seeks or pauses.
- `App.Subtitles.PlayClip("Audio/radio.ogg", speaker: "Radio")` plays a sound with the track of the same name beside it, here `radio.srt` or `radio.vtt`.
- `App.Subtitles.Show("Someone knocks.", seconds: 2, speaker: "Anna", color: red)` shows one text. Without seconds it stays as long as it takes to read.
- `App.Subtitles.Play(track)` shows a track without a sound. `new SubtitleTrack(name, cues)` makes one in a script.

A WebVTT cue names its speaker with `<v Anna>`. At most three subtitles show at once, and older ones go first.

The player turns subtitles on and off and sets their size, background and speaker names on the **Language and subtitles** page of the [settings menu](PLAYER_SETTINGS.md). They are on by default. `App.Subtitles.FontSize`, `MaxWidth` and `BottomMargin` set the game's own look.

## Cutscenes

The **Cutscene** component holds steps that run from top to bottom:

| Step | What it does |
| --- | --- |
| **Shot** | Shows a virtual camera, blending over the seconds. Without a node it returns to the game's camera |
| **Move** | Moves a node, such as a virtual camera, to the place of another |
| **Animate** | Plays a clip or a state of the node's **Animator** |
| **Wait** | Waits |
| **Line** | Says a line as a subtitle, with or without a voice |
| **Dialogue** | Holds a conversation |
| **Fade** | Covers the picture with a colour, or uncovers it |
| **Call** | Calls `OnStoryEvent` on the scripts of a node |
| **Parameter** | Sets a parameter of the node's [animator controller](ANIMATOR_CONTROLLER.md), such as a trigger, and waits for the state it leads to, if you name one |

A step without **Wait for its end** runs together with the next. `App.Cutscenes.Play(node)` starts the list, `Play(new CutsceneSettings { Steps = [...] })` one from a script, and **Play with the scene** starts it by itself.

The first press of any key, button or the screen shows a **Skip** button. Then **Enter**, **Space**, **Esc**, **A**, **B** or a press on the button skips. Skipping puts every step in its final state: nodes arrive, `set` and `do` run and calls are made, so the game is the same as after watching. A conversation stops at a choice, which the player still has to make. While its box is open, the **Skip** button is in the box. Clear **Can be skipped** to prevent it.

`App.Cutscenes.Fade(1, 0.5f)` covers the picture without a cutscene and `Fade(0)` uncovers it.

## The graph in the editor

**View → Dialogue**, or a double-click on the file, opens the graph. Drag from the dot of a choice or a jump to a node to link it, and onto empty space to add a node there. The panel on the right edits speakers, variables and steps. **Text** shows the same file as text. Changes save by themselves. The window has its own undo: **Ctrl+Z** and **Ctrl+Y** work on the dialogue while the window has the focus. If another program leaves the file so that it cannot be read, the window says why and takes no changes until it can.

The wheel zooms and a drag on empty space moves the view, as in the Animator and Logic graph windows. During Play the current node and line are highlighted, and the graph follows the talk.

The Problems list reports links to missing nodes, unknown speakers and variables, missing voices and lines it cannot read, with the line of the file. It also names components and cutscene steps that point to a missing node or camera.

The CLI and MCP commands are `dialogue_read`, `dialogue_set`, `dialogue_keys` and `subtitles_read`, and `component_set` with `dialogue`, `subtitles` or `cutscene`.

## Translate the texts

Every text has a key: for `Story/guard.dialogue`, `Story/guard.start.1` is the first line or choice of node `start` and `Story/guard.speaker.you` a name. `Story/halt.2` is the second cue of `Story/halt.srt`. `Story/halt.speaker.Anna` is the name of someone who speaks in it. Give the texts of cutscene steps a **Key** yourself; the speaker's name has `.speaker` after it. **Write keys** puts them into the file, so that moving a line does not change its key.

Put the translations under these keys in the project's [string tables](LOCALIZATION.md). A text whose key is in no table shows as written. When the player changes the language, the line, the choices and the subtitles on the screen change with it.

`{expressions}` are filled in afterwards, so a translation can move them.

Set `App.Dialogue.Translate` to take the texts from somewhere else. It gets the key and the text as written, and returns the text to show.

## In the browser

Everything above works in the web player. A web export includes the dialogue files, voices and tracks that its scenes use. List files that only scripts open in the build's `extraAssets`.
