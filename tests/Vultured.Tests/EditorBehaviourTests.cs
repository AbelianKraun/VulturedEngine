using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>The C# behaviours of a node as the Inspector edits them: each one removable with undo, and its script openable.</summary>
public class EditorBehaviourTests
{
    [Fact]
    public void Removing_a_behaviour_is_one_undo_step_that_puts_it_back_in_place()
    {
        var scene = SceneEditing.NewScene(demo: false);
        var lamp = new Node("Lamp");
        lamp.Behaviours.AddRange(["Scripts.Flicker", "Scripts.Sway"]);
        scene.Root.Add(lamp);
        var history = new EditHistory(scene);

        // What the Inspector's Remove behaviour does: the same SceneEditing.Bind as the script_bind tool, recorded for the node.
        var before = SceneEditState.Capture(scene, [lamp]);
        SceneEditing.Bind(scene, lamp.Id, "Scripts.Flicker", false);
        history.Record("Remove Scripts.Flicker from Lamp", before, SceneEditState.Capture(scene, [lamp]));

        Assert.Equal(["Scripts.Sway"], lamp.Behaviours);
        Assert.Single(history.Steps);
        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(["Scripts.Flicker", "Scripts.Sway"], SceneEditing.Find(scene, lamp.Id).Behaviours);
        history.Jump(1, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(["Scripts.Sway"], SceneEditing.Find(scene, lamp.Id).Behaviours);
    }

    [Fact]
    public void A_behaviour_finds_the_script_named_like_its_class_in_any_folder()
    {
        string[] files = ["Assets/Scripts/Rotate.cs", "Assets/Enemies/Zombie.cs", "Assets/Scripts/ZombieSpawner.cs"];

        Assert.Equal("Assets/Enemies/Zombie.cs", ScriptSources.SourceFile("Scripts.Zombie", files));
        Assert.Equal("Assets/Scripts/Rotate.cs", ScriptSources.SourceFile("Rotate", files));
        Assert.Null(ScriptSources.SourceFile("Scripts.Missing", files));
    }

    [Fact]
    public void Edit_script_opens_the_file_in_visual_studio_or_with_the_project_folder_in_another_editor()
    {
        var folder = Path.Combine(Path.GetTempPath(), "vultured-ide-" + Guid.NewGuid().ToString("N"));
        var project = new Workspace(folder);
        var file = Path.Combine(folder, "Assets/Scripts/Rotate.cs");
        var solution = Path.Combine(folder, "Game.slnx");
        var devenv = Path.Combine(folder, "IDE", "devenv.exe");

        var visualStudio = ProjectIde.Command(project, solution, devenv, file);
        Assert.Equal(["/Edit", file], visualStudio.ArgumentList);
        var code = ProjectIde.Command(project, solution, Path.Combine(folder, "bin", "code"), file);
        Assert.Equal([project.PathOnDisk, file], code.ArgumentList);
        Assert.Equal([solution], ProjectIde.Command(project, solution, devenv, null).ArgumentList);
    }
}
