using System.Text.RegularExpressions;

namespace Vultured.Player;

/// <summary>Dialogues and subtitle tracks, which are text files the project keeps as written.</summary>
internal sealed partial class ProjectAssets
{
    public static bool IsDialogue(string key) => key.EndsWith(DialogueAsset.Extension, StringComparison.OrdinalIgnoreCase);

    public static bool IsSubtitleTrack(string key) => SubtitleTrack.Is(key);

    public string[] ListDialogues() => Directory.Exists(directory) ? ListFiles().Where(IsDialogue).ToArray() : [];

    /// <summary>The dialogue with the lines that could be read, and what is wrong with the others and with its links.</summary>
    public DialogueAsset ReadDialogue(string key, out IReadOnlyList<DialogueProblem> problems)
    {
        var dialogue = DialogueAsset.Read(ReadDialogueText(key), Dialogues.NameOf(key), out var unread);
        problems = [.. unread.Concat(dialogue.Check()).OrderBy(problem => problem.Line)];
        return dialogue;
    }

    public string ReadDialogueText(string key)
    {
        if (!IsDialogue(key)) throw new ArgumentException($"'{key}' is not a dialogue. Expected an Assets path ending in {DialogueAsset.Extension}.");
        return ReadText(key);
    }

    public void WriteDialogue(string key, string text, bool overwrite)
    {
        if (!IsDialogue(key)) throw new ArgumentException($"Expected an Assets path ending in {DialogueAsset.Extension}.");
        var path = TextureFile(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Workspace.Write(path, text, overwrite);
        _ = Metadata(key);
    }

    public SubtitleTrack ReadSubtitles(string key)
    {
        if (!IsSubtitleTrack(key)) throw new ArgumentException($"'{key}' is not a subtitle track. Expected an Assets path ending in .srt or .vtt.");
        return SubtitleTrack.Parse(ReadText(key), key[..key.LastIndexOf('.')]);
    }

    /// <summary>The track <see cref="Subtitles.PlayClip"/> finds beside a sound, or null.</summary>
    public string? TrackBeside(string audio) => SubtitleTrack.Extensions.Select(extension => Path.ChangeExtension(audio, extension))
        .FirstOrDefault(track => Has(track));

    /// <summary>Checks that a component names a dialogue that exists. What is wrong inside the file is listed with the file.</summary>
    public void ValidateDialogue(string key)
    {
        if (!IsDialogue(key)) throw new ArgumentException($"'{key}' is not a dialogue. Choose a {DialogueAsset.Extension} file.");
        Present(key);
    }

    public void ValidateSubtitles(string key)
    {
        if (!IsSubtitleTrack(key)) throw new ArgumentException($"'{key}' is not a subtitle track. Choose an .srt or .vtt file.");
        Present(key);
    }

    public void ValidateVoice(string key) => ValidateSounds(new() { Clips = [key] });

    /// <summary>The recordings a dialogue names. A replacement is written into its line, so the rest of the file stays as typed.</summary>
    private static string VisitVoices(string text, Func<string, string> visit)
    {
        foreach (var voice in DialogueAsset.Read(text, "", out _).Voices)
        {
            var updated = visit(voice);
            if (updated == voice) continue;
            var old = Regex.Escape(DialogueAsset.EscapeSetting(voice));
            text = Regex.Replace(text, $@"(?<=\bvoice\s*:\s*){old}(?=\s*[,\]])", DialogueAsset.EscapeSetting(updated).Replace("$", "$$", StringComparison.Ordinal));
        }
        return text;
    }
}
