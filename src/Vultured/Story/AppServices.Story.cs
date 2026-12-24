using Vultured.Ui;

namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>The conversations of the scene: <c>App.Dialogue.Start("Talk/guard.dialogue")</c>.</summary>
    public Dialogues Dialogue => Story.Dialogue;

    /// <summary>The subtitles of the scene, for dialogues, sounds and anything else.</summary>
    public Subtitles Subtitles => Story.Subtitles;

    /// <summary>The cutscenes of the scene: <c>App.Cutscenes.Play(node)</c>, and fades of the picture.</summary>
    public Cutscenes Cutscenes => Story.Cutscenes;

    private SceneStory? _story;
    internal SceneStory Story => _story ??= new(this, _scene, _scripts);

#if VULTURED_BROWSER
    internal Gui? StoryGui => Gui;
#else
    // The settings menu knows the GUI also of a host that runs scenes without an application, as the tests do.
    internal Gui? StoryGui => _application?.Gui ?? SettingsMenu.Gui;
#endif

    /// <summary>Moves conversations, subtitles and cutscenes on. Costs nothing in a scene that has none.</summary>
    internal void UpdateStory(Time time)
    {
        // A session that only runs scripts, as some tests make, has no scene.
        if (_scene is null) return;
        var nodes = _scene.Cameras.StoryNodes;
        if (_story is null && nodes.Count == 0) return;
        Story.Update(time, nodes);
    }

    internal void EndStory()
    {
        _story?.Close();
        _story = null;
    }
}
