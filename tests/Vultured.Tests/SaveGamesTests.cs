using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Silk.NET.Input;
using Vultured.Editor;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Save slots and settings on real files, driven by scripts in a host that loads scenes as the player does.</summary>
public sealed class SaveGamesTests : IDisposable
{
    private static readonly Guid CrateId = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid LampId = new("22222222-2222-2222-2222-222222222222");
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured saves ");

    public void Dispose() => _root.Delete(recursive: true);

    /// <summary>The example of a script with state of its own next to its saved fields.</summary>
    public sealed class Crate : Behaviour, ISaveable
    {
        public int Pushes;
        public Node? Lamp;
        public string? Label = "new";
        private readonly List<string> _log = [];
        public (int Pushes, float X, int Coins) AtStart;
        public (int Pushes, bool LampVisible) AtRead;

        public IReadOnlyList<string> Pushers => _log;

        public override void Start() => AtStart = (Pushes, Node.Transform.Position.X, App.Saves.Data.Get("coins", 0));

        public void Push(string who)
        {
            Pushes++;
            _log.Add(who);
            Node.Transform.Position += Vector3.UnitX;
        }

        public void WriteState(SaveSection state) => state.SetList("pushers", _log);

        public void ReadState(SaveSection state)
        {
            AtRead = (Pushes, Scene.Root.Find("Lamp")!.Visible);
            _log.Clear();
            _log.AddRange(state.GetList<string>("pushers"));
        }
    }

    /// <summary>The example of a checkpoint: a script that saves as soon as its level starts.</summary>
    public sealed class Checkpoint : Behaviour
    {
        public Task<SaveInfo>? Saved;
        public override void Start() => Saved = App.Saves.Save("checkpoint");
    }

    /// <summary>Loads scenes, starts their scripts and ticks the saves as ScenePlayer does, without a window.</summary>
    private sealed class Game : IDisposable
    {
        private readonly Dictionary<string, (Scene Scene, ScriptSession Scripts)> _running = [];
        private readonly Time _time = new() { FixedStep = 0.25f };
        public Time Time => _time;
        public readonly SaveGames Saves;
        public readonly SceneLoading Loading;
        public readonly PhysicsWorld? World;
        public readonly Dictionary<Node, PhysicsBody> Bodies = [];

        public Game(ISaveStorage storage, string[]? scenes = null, bool physics = false, bool checkpoint = false)
        {
            World = physics ? new() : null;
            Loading = new(scenes ?? ["Yard", "Sky"], name => Read(name, checkpoint), (name, scene, mode) =>
            {
                ScriptSession session = null!;
                foreach (var node in scene.Root.Children)
                    if (node.Components?.Body is { } body && World is not null)
                        Bodies[node] = PhysicsAuthoring.CreateBody(World, node, body, _ => null);
                var services = new AppServices(null!, scene, null!, () => World!, node => Bodies.GetValueOrDefault(node), _ => null, _ => null, _ => null, _ => null,
                    _ => { }, key => key, () => session, null!, _ => null) { SaveStore = Saves, SceneLoader = Loading };
                session = ScriptSession.FromCompiled(scene, null!, services, type => type == typeof(Crate).FullName ? new Crate() : new Checkpoint());
                Saves!.Start(new(Saves, name, mode == SceneLoadMode.Additive), scene, services, session);
                if (mode == SceneLoadMode.Replace) Saves!.Replace(() => { foreach (var old in _running.Keys.ToArray()) Remove(old); });
                _running.Add(name, (scene, session));
            }, Remove);
            Saves = new(storage, Loading);
        }

        private void Remove(string name)
        {
            if (!_running.Remove(name, out var item)) return;
            item.Scripts.Dispose();
            Saves.Remove(item.Scene);
        }

        private static Scene Read(string name, bool checkpoint) => SceneSerializer.Load(name == "Sky"
            ? """{"version": 4, "root": {"name": "Root", "children": [{"name": "Moon", "id": "33333333-3333-3333-3333-333333333333", "components": {"saveable": {}}}]}}"""
            : $$"""
              {"version": 4, "root": {"name": "Root", "children": [
                {"name": "Crate", "id": "{{CrateId}}", "behaviours": ["{{typeof(Crate).FullName}}"{{(checkpoint ? $", \"{typeof(Checkpoint).FullName}\"" : "")}}],
                 "components": {"saveable": {}, "body": {"motion": 1} } },
                {"name": "Lamp", "id": "{{LampId}}", "components": {"saveable": {"transform": false} } },
                {"name": "Rock"} ] } }
              """, _ => null, _ => null);

        public Game Play(string scene = "Yard")
        {
            var load = Loading.Load(scene);
            Frames(1);
            load.GetAwaiter().GetResult();
            return this;
        }

        public Game Frames(int count)
        {
            for (var i = 0; i < count; i++)
            {
                Loading.Update();
                _time.Advance(0);
                Saves.Update(_time);
                foreach (var (_, scripts) in _running.Values) scripts.Update(_time);
                _time.CountFrame();
            }
            return this;
        }

        public Scene Scene(string name = "Yard") => _running[name].Scene;
        public Node Node(string name) => Scene().Root.Find(name)!;
        public Crate Crate => _running["Yard"].Scripts.Find<Crate>(Node("Crate"))!;
        public T Script<T>() where T : Behaviour => _running["Yard"].Scripts.Find<T>(Node("Crate"))!;

        public void Dispose()
        {
            foreach (var name in _running.Keys.ToArray()) Remove(name);
            Loading.Dispose();
            Saves.Close();
            World?.Dispose();
        }
    }

    private FileSaveStorage Files => new(_root.FullName);
    private string SlotPath(string slot) => Path.Combine(_root.FullName, "saves", slot + ".json");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_save_holds_the_marks_in_the_ground_unless_the_scene_leaves_them_out(bool saved)
    {
        var at = new Vector3(1, 0, 1);
        using (var game = new Game(Files).Play())
        {
            game.Scene().GroundMarks.Settings = new() { Enabled = true, Save = saved };
            Assert.True(game.Scene().GroundMarks.Stamp(new(at, Vector2.One) { Marks = SurfaceMarks.Mud }));
            var saving = game.Saves.Save("one");
            game.Frames(2);
            await saving;
        }
        using (var game = new Game(Files).Play())
        {
            game.Scene().GroundMarks.Settings = new() { Enabled = true, Save = saved };
            var loading = game.Saves.Load("one");
            for (var i = 0; i < 200 && !loading.IsCompleted; i++)
            {
                game.Frames(1);
                await Task.Delay(5);
            }
            await loading;
            // The level of the test has no marks of its own, so its file leaves them off.
            Assert.Equal(saved ? SurfaceMarks.Mud.Depth : 0, game.Scene().GroundMarks.DepthAt(at), 3);
        }
    }

    [Fact]
    public async Task Data_of_every_type_comes_back_in_the_next_session()
    {
        using (var game = new Game(Files).Play())
        {
            var data = game.Saves.Data;
            data.Set("coins", 12);
            data.Set("score", long.MaxValue);
            data.Set("health", 0.1f);
            data.Set("ratio", 1 / 3d);
            data.Set("hard", true);
            data.Set("name", "Zoë \"Z\"");
            data.Set("jump", Key.Space);
            data.Set("spawn", new Vector3(1, -2, 0.5f));
            data.SetList("keys", ["red", "blue"]);
            data.Section("quests").Section("bridge").Set("step", 3);
            await game.Saves.Save("Slot 1", "The bridge", [1, 2, 3]);
        }

        using var next = new Game(Files).Play();
        var load = next.Saves.Load("slot 1");
        next.Frames(1);
        var info = await load;

        Assert.Equal(("Slot 1", "The bridge", "Yard", 1), (info.Slot, info.Title, info.Scene, info.Version));
        Assert.Equal(new byte[] { 1, 2, 3 }, info.Thumbnail);
        var loaded = next.Saves.Data;
        Assert.Equal((12, long.MaxValue, 0.1f, 1 / 3d, true), (loaded.Get("coins", 0), loaded.Get("score", 0L), loaded.Get("health", 0f), loaded.Get("ratio", 0d), loaded.Get("hard", false)));
        Assert.Equal(("Zoë \"Z\"", Key.Space, new Vector3(1, -2, 0.5f)), (loaded.Get("name", ""), loaded.Get("jump", Key.A), loaded.Get("spawn", Vector3.Zero)));
        Assert.Equal(["red", "blue"], loaded.GetList<string>("keys"));
        Assert.Equal(3, loaded.Section("quests").Section("bridge").Get("step", 0));
        Assert.Equal(7, loaded.Get("missing", 7));
        Assert.Equal(7, loaded.Get("name", 7));
        Assert.Throws<ArgumentException>(() => loaded.Set("when", DateTime.UnixEpoch));
    }

    [Fact]
    public async Task A_load_restores_nodes_fields_and_custom_state_after_Start()
    {
        using var game = new Game(Files).Play();
        var crate = game.Crate;
        crate.Push("Ann");
        crate.Push("Bob");
        crate.Lamp = game.Node("Lamp");
        crate.Label = null;
        game.Node("Lamp").Visible = false;
        game.Node("Lamp").Transform.Position = Vector3.One;
        game.Node("Rock").Transform.Position = Vector3.One;
        game.Saves.Data.Set("coins", 5);
        var saving = game.Saves.Save("quick");
        // The save holds this moment, whatever happens before the file is written.
        crate.Push("Eve");
        game.Saves.Data.Set("coins", 0);
        await saving;
        var before = game.Scene();

        var load = game.Saves.Load("quick");
        Assert.Same(before, game.Scene());
        game.Frames(1);
        await load;

        Assert.NotSame(before, game.Scene());
        var loaded = game.Crate;
        Assert.Equal((0, 0f, 5), loaded.AtStart);
        Assert.Equal((2, false), loaded.AtRead);
        Assert.Equal(["Ann", "Bob"], loaded.Pushers);
        Assert.Equal((new Vector3(2, 0, 0), null, game.Node("Lamp")), (game.Node("Crate").Transform.Position, loaded.Label, loaded.Lamp));
        // Lamp leaves its transform out and Rock is not Saveable.
        Assert.Equal((Vector3.Zero, Vector3.Zero), (game.Node("Lamp").Transform.Position, game.Node("Rock").Transform.Position));
    }

    [Fact]
    public async Task A_moving_body_continues_from_the_saved_pose_and_velocity()
    {
        using var game = new Game(Files, physics: true).Play();
        var body = game.Bodies[game.Node("Crate")];
        body.SetPose(new(3, 4, 5), Quaternion.Identity);
        game.Node("Crate").Transform.Position = new(3, 4, 5);
        body.LinearVelocity = new(1, 2, 3);
        body.AngularVelocity = new(0, 4, 0);
        await game.Saves.Save("air");

        _ = game.Saves.Load("air");
        game.Frames(1);

        var restored = game.Bodies[game.Node("Crate")];
        Assert.NotSame(body, restored);
        Assert.Equal((new Vector3(3, 4, 5), new Vector3(1, 2, 3), new Vector3(0, 4, 0)), (restored.Position, restored.LinearVelocity, restored.AngularVelocity));
    }

    [Fact]
    public async Task Additive_scenes_come_back_with_their_state_and_play_time_continues()
    {
        using var game = new Game(Files).Play();
        _ = game.Loading.Load("Sky", SceneLoadMode.Additive);
        game.Frames(4);
        game.Scene("Sky").Root.Find("Moon")!.Transform.Position = new(0, 9, 0);
        var saved = await game.Saves.Save("night");
        Assert.Equal(TimeSpan.FromSeconds(1), saved.PlayTime);
        _ = game.Loading.Load("Sky");
        game.Frames(9);

        var load = game.Saves.Load("night");
        game.Frames(1);
        Assert.False(load.IsCompleted);
        // Saved between the two scenes, it still holds both.
        var again = game.Saves.Save("again");
        game.Frames(1);
        await load;
        await again;

        Assert.Equal(new Vector3(0, 9, 0), game.Scene("Sky").Root.Find("Moon")!.Transform.Position);
        Assert.Equal(["Yard", "Sky"], JsonNode.Parse(File.ReadAllText(SlotPath("again")))!["scenes"]!.AsArray().Select(scene => (string)scene!["name"]!));
        Assert.Equal(TimeSpan.FromSeconds(1.5), game.Saves.PlayTime);
    }

    [Fact]
    public async Task A_save_from_Start_holds_the_started_scene()
    {
        using var game = new Game(Files, checkpoint: true).Play();
        var info = await game.Script<Checkpoint>().Saved!;
        Assert.Equal("Yard", info.Scene);
        Assert.Equal(["checkpoint"], game.Saves.List().Select(save => save.Slot));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"format\": 1, \"version\": 1, \"slot\": \"bad\"")]
    [InlineData("[]")]
    [InlineData("{\"format\": 99}")]
    [InlineData("{\"format\":1,\"version\":1,\"slot\":\"bad\",\"savedAt\":\"2026-01-01T00:00:00.0000000+00:00\",\"playTime\":0,\"data\":{\"coins\":9},\"scenes\":[{\"name\":\"Yard\",\"nodes\":[{\"id\":\"11111111-1111-1111-1111-111111111111\",\"position\":\"far\"}]}]}")]
    public async Task A_damaged_slot_is_reported_and_the_game_goes_on(string text)
    {
        using var game = new Game(Files).Play();
        game.Saves.Data.Set("coins", 1);
        await game.Saves.Save("good");
        File.WriteAllText(SlotPath("bad"), text);
        var scene = game.Scene();

        await Assert.ThrowsAsync<InvalidDataException>(() => game.Saves.Load("bad"));
        await Assert.ThrowsAsync<FileNotFoundException>(() => game.Saves.Load("none"));
        game.Frames(2);

        Assert.Same(scene, game.Scene());
        Assert.Equal(1, game.Saves.Data.Get("coins", 0));
        Assert.Equal([("good", true), ("bad", false)], game.Saves.List().Select(save => (save.Slot, save.Error is null)));
    }

    [Fact]
    public async Task An_older_save_is_migrated_and_a_newer_one_is_refused()
    {
        using (var old = new Game(Files, ["Garden"]).Play("Garden"))
        {
            old.Saves.Data.Set("gold", 40);
            await old.Saves.Save("old");
        }

        using var game = new Game(Files).Play();
        game.Saves.Version = 3;
        game.Saves.Migrate = save =>
        {
            Assert.Equal(1, save.Version);
            save.RenameScene("Garden", "Yard");
            save.Data.Set("coins", save.Data.Get("gold", 0) * 10);
            save.Data.Remove("gold");
        };
        var load = game.Saves.Load("old");
        game.Frames(1);
        var info = await load;

        Assert.Equal(("Yard", 3), (info.Scene, info.Version));
        Assert.Equal((400, false), (game.Saves.Data.Get("coins", 0), game.Saves.Data.Has("gold")));
        await game.Saves.Save("old");
        game.Saves.Version = 2;
        await Assert.ThrowsAsync<InvalidDataException>(() => game.Saves.Load("old"));

        game.Saves.Version = 4;
        game.Saves.Migrate = _ => throw new NotSupportedException("too old");
        await Assert.ThrowsAsync<NotSupportedException>(() => game.Saves.Load("old"));
        Assert.Equal(400, game.Saves.Data.Get("coins", 0));
    }

    [Fact]
    public async Task A_failed_write_keeps_the_old_save()
    {
        using var game = new Game(Files).Play();
        game.Saves.Data.Set("coins", 1);
        await game.Saves.Save("slot");
        var before = File.ReadAllText(SlotPath("slot"));
        game.Saves.Data.Set("coins", 2);

        // A folder in the way fails the final rename on every system, after the new text was written beside it.
        File.Move(SlotPath("slot"), SlotPath("slot") + ".kept");
        Directory.CreateDirectory(SlotPath("slot"));
        await Assert.ThrowsAnyAsync<Exception>(() => game.Saves.Save("slot"));
        Directory.Delete(SlotPath("slot"));
        File.Move(SlotPath("slot") + ".kept", SlotPath("slot"));
        if (OperatingSystem.IsWindows())
            using (File.Open(SlotPath("slot"), FileMode.Open, FileAccess.Read, FileShare.Read))
                await Assert.ThrowsAnyAsync<Exception>(() => game.Saves.Save("slot"));

        Assert.Equal(before, File.ReadAllText(SlotPath("slot")));
        Assert.Equal([SlotPath("slot")], Directory.GetFiles(Path.Combine(_root.FullName, "saves")));
        // The queue still works after the failures.
        await game.Saves.Save("slot");
        Assert.NotEqual(before, File.ReadAllText(SlotPath("slot")));
    }

    [Fact]
    public async Task A_slot_goes_by_the_name_of_its_file()
    {
        using var game = new Game(Files).Play();
        await game.Saves.Save("Slot 1");
        var folder = Path.Combine(Files.Location, "saves");
        File.Copy(Path.Combine(folder, "slot 1.json"), Path.Combine(folder, "backup.json"));
        File.Copy(Path.Combine(folder, "slot 1.json"), Path.Combine(folder, "slot.old.json"));

        Assert.Equal(["Slot 1", "backup"], game.Saves.List().Select(save => save.Slot).Order(StringComparer.Ordinal));
        var load = game.Saves.Load("backup");
        game.Frames(1);
        Assert.Equal("backup", (await load).Slot);
        Assert.Equal("backup", game.Saves.Current);
    }

    [Fact]
    public async Task Slots_are_deleted_and_their_names_stay_inside_the_folder()
    {
        using var game = new Game(Files).Play();
        await game.Saves.Save("One");
        Assert.True(game.Saves.Exists("ONE"));
        Assert.True(await game.Saves.Delete("one"));
        Assert.False(await game.Saves.Delete("one"));
        Assert.Empty(game.Saves.List());
        foreach (var name in new[] { "", "../up", "a/b", " a", "a.b", new string('a', 65) })
            Assert.Throws<ArgumentException>(() => { _ = game.Saves.Save(name); });
    }

    [Fact]
    public void Settings_persist_without_a_save_and_a_damaged_file_gives_defaults()
    {
        using (var game = new Game(Files).Play())
        {
            game.Time.Scale = 0; // Options are changed in a paused menu.
            game.Saves.Settings.Set("volume", 0.4f);
            game.Saves.Settings.Section("bindings").Set("jump", Key.J);
            game.Frames(1);
            Assert.False(File.Exists(Path.Combine(_root.FullName, "settings.json")));
            game.Frames(3);
            game.Saves.List(); // Waits for the queued write.
            Assert.True(File.Exists(Path.Combine(_root.FullName, "settings.json")));
            game.Saves.Settings.Set("quality", 2);
        }

        using (var game = new Game(Files))
        {
            Assert.Equal((0.4f, 2, Key.J), (game.Saves.Settings.Get("volume", 1f), game.Saves.Settings.Get("quality", 0),
                game.Saves.Settings.Section("bindings").Get("jump", Key.Space)));
        }

        File.WriteAllText(Path.Combine(_root.FullName, "settings.json"), "{\"volume\": 0.");
        using var damaged = new Game(Files);
        Assert.Equal(1f, damaged.Saves.Settings.Get("volume", 1f));
    }

    [Fact]
    public void A_host_without_a_catalog_restores_the_running_scene()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Box") { Components = new() { Saveable = new() } });
        ScriptSession session = null!;
        var saves = new SaveGames(Files);
        var services = new AppServices(null!, scene, null!, () => null!, _ => null, _ => null, _ => null, _ => null, _ => null,
            _ => { }, key => key, () => session, null!, _ => null) { SaveStore = saves };
        session = ScriptSession.FromCompiled(scene, null!, services, _ => new Crate());
        saves.Start(new(saves), scene, services, session);
        node.Transform.Position = Vector3.UnitY;
        _ = services.Saves.Save("here");
        node.Transform.Position = Vector3.Zero;

        var load = services.Saves.Load("here");
        Assert.Equal(Vector3.Zero, node.Transform.Position);
        saves.Update(new Time());

        Assert.True(load.IsCompletedSuccessfully);
        Assert.Equal(Vector3.UnitY, node.Transform.Position);
        session.Dispose();
        saves.Close();
    }

    [Fact]
    public async Task The_editor_commands_list_read_and_clear_the_saves_of_a_project()
    {
        var project = new Workspace(Path.Combine(_root.FullName, "project"));
        project.Initialize("Saves " + Guid.NewGuid().ToString("N"));
        var storage = EditorTools.SaveStorage(project.Settings);
        try
        {
            using (var game = new Game(storage).Play())
            {
                game.Saves.Data.Set("coins", 3);
                game.Saves.Settings.Set("volume", 0.5f);
                await game.Saves.Save("One");
                await game.Saves.Save("Two");
            }
            File.WriteAllText(Path.Combine(storage.Location, "saves", "two.json"), "{");

            var list = await Call("save_game_list", new { });
            Assert.Equal(["One", "two"], list.GetProperty("slots").EnumerateArray().Select(slot => slot.GetProperty("slot").GetString()));
            Assert.Equal(0.5f, list.GetProperty("settings").GetProperty("volume").GetSingle());
            Assert.Equal(3, (await Call("save_game_read", new { slot = "one" })).GetProperty("save").GetProperty("data").GetProperty("coins").GetInt32());
            Assert.Equal("{", (await Call("save_game_read", new { slot = "two" })).GetProperty("text").GetString());

            Assert.Equal(1, (await Call("save_game_clear", new { slot = "One" })).GetProperty("deleted").GetArrayLength());
            File.WriteAllText(Path.Combine(storage.Location, "saves", "two.old.json"), "{}");
            await Call("save_game_clear", new { settings = true });
            Assert.Empty(Directory.GetFiles(storage.Location, "*", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(storage.Location, recursive: true); }

        async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
            await new EditorTools(project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);
    }
}
