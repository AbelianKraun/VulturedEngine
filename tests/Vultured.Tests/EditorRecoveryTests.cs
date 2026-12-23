using System.Diagnostics;
using System.Text.Json;
using Vultured.Editor;

namespace Vultured.Tests;

public sealed class EditorRecoveryTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-recovery-tests-").FullName;
    private readonly Workspace _project;
    private readonly EditorPreferences _preferences = new() { AutosaveSeconds = 60, AutosaveEdits = 3 };
    private readonly List<SceneRecovery> _sessions = [];
    private readonly Scene _scene;
    private readonly EditHistory _history;
    private string _revision;

    public EditorRecoveryTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Recovery");
        var file = _project.Load("Main");
        (_scene, _revision) = (file.Scene, file.Revision);
        _history = new EditHistory(_scene);
        File.SetLastWriteTimeUtc(_project.ScenePath("Main"), DateTime.UtcNow.AddMinutes(-5));
    }

    public void Dispose()
    {
        foreach (var session in _sessions) session.Dispose();
        Directory.Delete(_path, recursive: true);
    }

    [Fact]
    public async Task An_edit_survives_a_crash_and_restores_into_the_scene_file()
    {
        var before = File.ReadAllText(_project.ScenePath("Main"));
        var (recovery, autosave) = StartEditor();
        AddNode("Lost lamp");
        Tick(autosave, 0);
        Tick(autosave, 59);
        Assert.Empty(await Copies());
        Tick(autosave, 60);
        recovery.Dispose();
        Assert.Equal(before, File.ReadAllText(_project.ScenePath("Main")));

        var copy = Assert.Single(await Copies());
        Assert.True(copy.GetProperty("offered").GetBoolean());
        Assert.Equal("Lost lamp", Assert.Single(copy.GetProperty("changes").GetProperty("added").EnumerateArray()).GetString());

        await Call("scene_recovery_restore", new { scene = "Main" });
        Assert.Contains(SceneEditing.Traverse(_project.Load("Main").Scene.Root), node => node.Name == "Lost lamp");
        Assert.Empty(await Copies());
    }

    [Fact]
    public async Task Enough_edits_write_a_copy_before_the_interval()
    {
        var (recovery, autosave) = StartEditor();
        Tick(autosave, 0);
        AddNode("One");
        AddNode("Two");
        Tick(autosave, 1);
        await recovery.Remove("none");
        Assert.Empty(await Copies());
        AddNode("Three");
        Tick(autosave, 2);
        recovery.Dispose();
        Assert.Single(await Copies());
    }

    [Fact]
    public async Task A_save_an_undo_to_the_saved_state_and_a_clean_close_each_remove_the_copy()
    {
        var (recovery, autosave) = StartEditor();
        AddNode("Saved");
        Tick(autosave, 0, force: true);
        _revision = _project.Save("Main", _scene, _revision);
        _history.MarkSaved(_scene);
        Tick(autosave, 1);
        recovery.Dispose();
        Assert.Empty(await Copies());

        (recovery, autosave) = StartEditor();
        AddNode("Undone");
        Tick(autosave, 0, force: true);
        _history.Jump(_history.Position - 1, _scene, _ => { });
        Tick(autosave, 1);
        recovery.Dispose();
        Assert.Empty(await Copies());

        (recovery, autosave) = StartEditor();
        AddNode("Discarded");
        Tick(autosave, 0, force: true);
        recovery.Close();
        Assert.Empty(await Copies());
    }

    [Fact]
    public async Task Play_and_a_disabled_preference_write_nothing()
    {
        var (recovery, autosave) = StartEditor();
        AddNode("Edited");
        Tick(autosave, 0);
        Tick(autosave, 500, editing: false);
        _preferences.Autosave = false;
        Tick(autosave, 1000);
        recovery.Dispose();
        Assert.Empty(await Copies());
    }

    [Fact]
    public async Task A_corrupt_copy_is_reported_and_does_not_hide_the_others()
    {
        CrashWithEdit("Good");
        var folder = SceneRecovery.ResolveFolder(_project, "");
        var good = Directory.GetFiles(folder, "*.recovery.json", SearchOption.AllDirectories).Single();
        var broken = Directory.CreateDirectory(Path.Combine(folder, "broken")).FullName;
        var text = File.ReadAllText(good);
        File.WriteAllText(Path.Combine(broken, "Main.recovery.json"), text[..(text.Length / 2)]);

        var copies = await Copies(compare: false);
        Assert.Equal(2, copies.Length);
        var corrupt = Assert.Single(copies, copy => copy.GetProperty("error").ValueKind == JsonValueKind.String);
        Assert.False(corrupt.GetProperty("offered").GetBoolean());
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Call("scene_recovery_restore", new { scene = "Main", copy = corrupt.GetProperty("copy").GetString() }));
        await Call("scene_recovery_restore", new { scene = "Main" });
        Assert.Contains(SceneEditing.Traverse(_project.Load("Main").Scene.Root), node => node.Name == "Good");
        await Call("scene_recovery_discard", new { copy = corrupt.GetProperty("copy").GetString() });
        Assert.Empty(await Copies());
    }

    [Fact]
    public async Task A_running_editors_copy_is_listed_but_cannot_be_taken()
    {
        var (recovery, autosave) = StartEditor();
        AddNode("Open elsewhere");
        Tick(autosave, 0, force: true);
        await recovery.Remove("none");

        var copy = Assert.Single(await Copies());
        Assert.True(copy.GetProperty("openInEditor").GetBoolean());
        await Assert.ThrowsAsync<ArgumentException>(() => Call("scene_recovery_restore", new { scene = "Main" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Call("scene_recovery_discard", new { copy = copy.GetProperty("copy").GetString() }));
    }

    [Fact]
    public async Task A_copy_older_than_its_file_is_not_offered_and_a_changed_file_needs_overwrite()
    {
        CrashWithEdit("Mine");
        await Call("node_add", new { scene = "Main", name = "Theirs" });
        File.SetLastWriteTimeUtc(_project.ScenePath("Main"), DateTime.UtcNow.AddMinutes(5));
        Assert.False(Assert.Single(await Copies()).GetProperty("offered").GetBoolean());

        File.SetLastWriteTimeUtc(_project.ScenePath("Main"), DateTime.UtcNow.AddMinutes(-5));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Call("scene_recovery_restore", new { scene = "Main" }));
        Assert.Single(await Copies());
        await Call("scene_recovery_restore", new { scene = "Main", overwrite = true });
        var names = SceneEditing.Traverse(_project.Load("Main").Scene.Root).Select(node => node.Name).ToArray();
        Assert.Contains("Mine", names);
        Assert.DoesNotContain("Theirs", names);
    }

    [Fact]
    public async Task Edits_restored_in_the_editor_stay_protected_until_they_are_saved()
    {
        CrashWithEdit("Restored");
        var (recovery, autosave) = StartEditor();
        autosave.Adopt(Assert.Single(recovery.List()), Document, 0);
        recovery.Dispose();
        Assert.True(Assert.Single(await Copies()).GetProperty("offered").GetBoolean());

        (recovery, autosave) = StartEditor();
        autosave.Adopt(Assert.Single(recovery.List()), Document, 0);
        _revision = _project.Save("Main", _scene, _revision);
        _history.MarkSaved(_scene);
        Tick(autosave, 1);
        recovery.Dispose();
        Assert.Empty(await Copies());
    }

    [Fact]
    public async Task An_older_copy_restored_in_the_editor_is_offered_again_after_another_crash()
    {
        CrashWithEdit("Restored");
        File.SetLastWriteTimeUtc(_project.ScenePath("Main"), DateTime.UtcNow);
        Assert.False(Assert.Single(await Copies()).GetProperty("offered").GetBoolean());

        var (recovery, autosave) = StartEditor();
        autosave.Adopt(Assert.Single(recovery.List()), Document, 0);
        recovery.Dispose();
        var copy = Assert.Single(await Copies());
        Assert.True(copy.GetProperty("offered").GetBoolean());
        Assert.Equal("Restored", Assert.Single(copy.GetProperty("changes").GetProperty("added").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task A_scene_that_cannot_be_copied_does_not_stop_the_others_and_waits_for_the_next_interval()
    {
        // Deeper than the JSON writer goes.
        var deep = new Scene();
        var deepHistory = new EditHistory(deep);
        var before = SceneEditState.Capture(deep);
        var parent = deep.Root;
        for (var level = 0; level < 40; level++) parent = parent.Add(new Node($"Level {level}"));
        for (var edit = 0; edit < 5; edit++)
        {
            deep.Root.Children[0].Name = $"Edit {edit}";
            var after = SceneEditState.Capture(deep);
            deepHistory.Record("Edit", before, after);
            before = after;
        }
        Assert.ThrowsAny<Exception>(() => SceneSerializer.Save(deep));
        AddNode("Healthy");
        var (recovery, autosave) = StartEditor();
        var errors = new List<string>();
        var sink = Log.Sink;
        Log.Sink = (level, message) =>
        {
            if (level == LogLevel.Error && message.Contains("Deep")) errors.Add(message);
        };
        try
        {
            void Update(double now) => autosave.Update(now, true, [new("Deep", deep, _revision, deepHistory), Document]);
            foreach (var now in new[] { 0, 0.5, 1, 59 }) Update(now);
            Assert.Single(errors);
            Update(60);
            Assert.Equal(2, errors.Count);
        }
        finally { Log.Sink = sink; }
        recovery.Dispose();
        Assert.Equal("Main", Assert.Single(await Copies()).GetProperty("scene").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("Backups/Scenes")]
    public async Task Copies_stay_out_of_git_even_without_an_ignore_rule(string folder)
    {
        File.Delete(Path.Combine(_path, ".gitignore"));
        _preferences.RecoveryFolder = folder;
        _preferences.Save(Path.Combine(_path, EditorPreferences.FileName));
        Git("init");
        var before = Git("status", "--porcelain", "--untracked-files=all");
        CrashWithEdit("Hidden");
        Assert.Single(await Copies());
        Assert.Equal(before, Git("status", "--porcelain", "--untracked-files=all"));
    }

    [Fact]
    public void The_recovery_folder_cannot_be_inside_assets_or_scenes()
    {
        Assert.Throws<ArgumentException>(() => SceneRecovery.ResolveFolder(_project, "Assets/Backup"));
        Assert.Throws<ArgumentException>(() => SceneRecovery.ResolveFolder(_project, Path.Combine(_path, "Scenes")));
    }

    private AutosaveDocument Document => new("Main", _scene, _revision, _history);

    private (SceneRecovery Recovery, SceneAutosave Autosave) StartEditor()
    {
        var recovery = new SceneRecovery(_project, SceneRecovery.ResolveFolder(_project, _preferences.RecoveryFolder));
        _sessions.Add(recovery);
        return (recovery, new SceneAutosave(recovery, _preferences));
    }

    private void Tick(SceneAutosave autosave, double now, bool editing = true, bool force = false) =>
        autosave.Update(now, editing, [Document], force);

    private void CrashWithEdit(string name)
    {
        var (recovery, autosave) = StartEditor();
        AddNode(name);
        Tick(autosave, 0, force: true);
        // Dispose without Close frees the lock and keeps the files, which is what the system does for a killed process.
        recovery.Dispose();
    }

    private void AddNode(string name)
    {
        var before = SceneEditState.Capture(_scene);
        SceneEditing.Add(_scene, null, "Empty", name);
        _history.Record("Add", before, SceneEditState.Capture(_scene));
    }

    private async Task<JsonElement[]> Copies(bool compare = true) =>
        (await Call("scene_recovery_list", new { compare })).GetProperty("copies").EnumerateArray().ToArray();

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);

    private string Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _path, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output;
    }
}
