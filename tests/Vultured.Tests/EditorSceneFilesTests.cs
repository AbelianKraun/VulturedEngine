using ImGuiNET;
using Vultured.Editor;

namespace Vultured.Tests;

public sealed class EditorSceneFilesTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-scene-files-").FullName;
    private readonly Workspace _project;
    private readonly SceneFiles _files;

    public EditorSceneFilesTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Files");
        _files = new SceneFiles(_project);
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private string MainFile => _project.ScenePath("Main");

    [Fact]
    public void A_scene_whose_file_and_folder_are_gone_is_saved_again()
    {
        var file = _project.Load("Main");
        file.Scene.Root.Add(new Node("Kept lamp"));
        Directory.Delete(Path.GetDirectoryName(MainFile)!, recursive: true);

        var revision = _project.Save("Main", file.Scene, file.Revision);

        Assert.Contains(SceneEditing.Traverse(_project.Load("Main").Scene.Root), node => node.Name == "Kept lamp");
        Assert.Equal(revision, _project.GetRevision("Main"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_scene_file_with_another_revision_is_still_a_conflict(bool expectsNoFile)
    {
        var file = _project.Load("Main");
        File.AppendAllText(MainFile, " ");
        var changed = File.ReadAllText(MainFile);

        Assert.Throws<InvalidOperationException>(() => _project.Save("Main", file.Scene, expectsNoFile ? null : file.Revision));
        Assert.Equal(changed, File.ReadAllText(MainFile));
    }

    [Fact]
    public void A_scene_without_its_file_is_unsaved_until_it_is_saved_or_the_file_returns()
    {
        var scene = _project.Load("Main").Scene;
        var history = new EditHistory(scene);
        Assert.False(history.IsDirty);

        history.FileMissing = true;
        Assert.True(history.IsDirty);
        Assert.False(history.HasEdits);
        history.FileMissing = false;
        Assert.False(history.IsDirty);

        history.FileMissing = true;
        history.MarkSaved(scene);
        Assert.False(history.IsDirty);
    }

    [Fact]
    public async Task A_scene_whose_file_goes_missing_gets_a_recovery_copy()
    {
        var file = _project.Load("Main");
        var history = new EditHistory(file.Scene);
        using var recovery = new SceneRecovery(_project, SceneRecovery.ResolveFolder(_project, ""));
        var autosave = new SceneAutosave(recovery, new());
        var document = new AutosaveDocument("Main", file.Scene, file.Revision, history);
        autosave.Update(0, editing: true, [document], force: true);
        File.Delete(MainFile);

        history.FileMissing = true;
        autosave.Update(1, editing: true, [document], force: true);

        for (var tries = 0; recovery.List().Count == 0 && tries < 100; tries++) await Task.Delay(20);
        Assert.Equal("Main", Assert.Single(recovery.List()).Scene);
    }

    [Fact]
    public void The_revision_of_a_scene_is_read_again_only_when_its_file_changed()
    {
        var revision = _files.Revision("Main");
        Assert.Equal(_project.GetRevision("Main"), revision);
        // Nobody can read the file now, but its time and length are still there to see.
        using (new FileStream(MainFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(revision, _files.Revision("Main"));

        File.AppendAllText(MainFile, " ");
        Assert.Equal(_project.GetRevision("Main"), _files.Revision("Main"));
        Assert.NotEqual(revision, _files.Revision("Main"));

        File.Delete(MainFile);
        Assert.Null(_files.Revision("Main"));
    }

    [Fact]
    public void A_scene_that_cannot_be_read_is_reported_by_name_once_for_each_change()
    {
        var good = File.ReadAllText(MainFile);
        File.WriteAllText(MainFile, "<<<<<<< HEAD\n" + good);
        var loads = 0;
        void Load()
        {
            loads++;
            _project.Load("Main");
        }

        var error = Assert.Throws<InvalidDataException>(() => _files.Follow("Main", _files.Revision("Main")!, Load));
        Assert.StartsWith("Main changed on disk and could not be read: ", error.Message);
        _files.Follow("Main", _files.Revision("Main")!, Load);
        Assert.Equal(1, loads);

        File.WriteAllText(MainFile, good + " ");
        _files.Follow("Main", _files.Revision("Main")!, Load);
        Assert.Equal(2, loads);
    }

    [Fact]
    public void A_scene_that_names_a_missing_asset_loads_once_the_asset_is_there()
    {
        var missing = "one is missing";
        var loads = 0;
        void Load()
        {
            loads++;
            if (missing.Length > 0) throw new FileNotFoundException(missing);
        }
        void Follow() => _files.Follow("Main", _files.Revision("Main")!, Load);

        Assert.Throws<InvalidDataException>(Follow);
        Follow();
        Assert.Equal(1, loads);

        // Another asset came: the scene is tried again, and the same reason is not told again.
        _files.Retry();
        Follow();
        Follow();
        Assert.Equal(2, loads);
        missing = "two is missing";
        _files.Retry();
        Assert.Throws<InvalidDataException>(Follow);

        missing = "";
        _files.Retry();
        Follow();
        Assert.Equal(4, loads);
    }

    [Fact]
    public void One_scene_that_cannot_be_saved_does_not_stop_the_others()
    {
        var tried = new List<string>();
        var report = SaveReport.Of(["Main", "Coast", "Cave", "Clean"], name =>
        {
            tried.Add(name);
            if (name == "Main") throw new InvalidOperationException("It changed on disk.");
            return name != "Clean";
        });

        Assert.Equal(["Main", "Coast", "Cave", "Clean"], tried);
        Assert.Equal(["Coast", "Cave"], report.Saved);
        Assert.Equal(["Main was not saved: It changed on disk."], report.Failures);
        Assert.Equal("Main was not saved: It changed on disk.", Assert.Throws<IOException>(() => report.ThrowIfFailed()).Message);
    }

    [Theory]
    [InlineData(0, "No changes to save")]
    [InlineData(1, "Saved Scene0")]
    [InlineData(3, "Saved 3 scenes")]
    public void Saving_tells_what_was_saved(int changed, string message) =>
        Assert.Equal(message, SaveReport.Of(["Scene0", "Scene1", "Scene2", "Scene3"], name => name[^1] - '0' < changed).ThrowIfFailed().Summary);

    [Fact]
    public void The_console_draws_only_the_rows_in_view_and_keeps_the_height_of_all()
    {
        var previous = ImGui.GetCurrentContext();
        var context = ImGui.CreateContext();
        ImGui.SetCurrentContext(context);
        try
        {
            ImGui.GetIO().DisplaySize = new(800, 600);
            ImGui.GetIO().Fonts.GetTexDataAsRGBA32(out IntPtr _, out _, out _);
            var drawn = new HashSet<int>();
            var height = 0f;
            for (var frame = 0; frame < 3; frame++)
            {
                drawn.Clear();
                ImGui.NewFrame();
                ImGui.SetNextWindowSize(new(400, 200));
                ImGui.Begin("Rows");
                var top = ImGui.GetCursorPosY();
                EditorApp.DrawVisibleRows(5, 1000, index =>
                {
                    drawn.Add(index);
                    ImGui.Selectable($"Row {index}");
                });
                height = ImGui.GetCursorPosY() - top;
                ImGui.End();
                ImGui.EndFrame();
            }

            Assert.Contains(5, drawn);
            Assert.InRange(drawn.Count, 5, 40);
            Assert.True(height > 995 * 13, $"The rows out of view keep their room, but all take {height}.");
        }
        finally
        {
            ImGui.DestroyContext(context);
            ImGui.SetCurrentContext(previous);
        }
    }
}
