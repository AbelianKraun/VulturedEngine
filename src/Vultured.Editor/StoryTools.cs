using System.Text.Json;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] StoryTools() =>
    [
        Sync("dialogue_read", "Read a .dialogue file: its text as written, speakers, variables, nodes and where they lead, texts with their translation keys, voices and problems with line numbers.", true, a =>
        {
            var key = a.Text("asset");
            return new { text = Assets.ReadDialogueText(key), dialogue = Described(key) };
        }, [AssetPath()]),
        Sync("dialogue_set", "Create or replace a .dialogue file from its text and return what is wrong with it. docs/DIALOGUE.md describes the format.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var text = a.TextOrNull("text") ?? DialogueEditing.Starter;
            // Lines the reader does not know would be left out of the game, so they are refused here.
            _ = DialogueAsset.Parse(text, Dialogues.NameOf(key));
            Assets.WriteDialogue(key, text, overwrite: File.Exists(Assets.TextureFile(key)));
            return Described(key);
        }, [Value("asset", $"Path relative to Assets, ending in {DialogueAsset.Extension}."),
            Value("text", "The whole file: 'speaker guard \"Night guard\" #ffcc66', 'var coins = 3', ':: node', 'guard: Text {coins} [voice: Audio/a.ogg, shot: Camera node, blend: 0.5, time: 2, key: my.key, if: coins > 1]', "
                + "': Narration', '* Choice -> node [if: …]', 'set coins = coins - 1', 'do event argument', 'if condition -> node', '-> node' and '-> end'. Without it, a short example.", false)]),
        Sync("dialogue_keys", "Write the translation key of every speaker, line and choice into a .dialogue file, so that moving a line keeps its translations.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var dialogue = DialogueAsset.Parse(Assets.ReadDialogueText(key), Dialogues.NameOf(key)).WithKeys();
            Assets.WriteDialogue(key, dialogue.ToText(), overwrite: true);
            return Described(key);
        }, [AssetPath()]),
        Sync("subtitles_read", "Read an .srt or .vtt file: its cues with start and end in seconds, speaker, text and translation key.", true, a =>
        {
            var track = Assets.ReadSubtitles(a.Text("asset"));
            return new { asset = a.Text("asset"), duration = track.Duration, cues = track.Cues.Select((cue, index) => new { cue.Start, cue.End, cue.Speaker, cue.Text, key = track.KeyOf(index) }) };
        }, [AssetPath()]),
    ];

    private object Described(string key) => DialogueEditing.Describe(key, Assets.ReadDialogue(key, out var problems), problems);
}
