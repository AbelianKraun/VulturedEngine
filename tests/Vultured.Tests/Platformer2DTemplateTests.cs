using System.Numerics;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>Plays the 2D platformer template without a window: its own scene, scripts and input map, and a script of key presses.</summary>
[Collection("Physics")]
public sealed class Platformer2DTemplateTests : IClassFixture<Platformer2DTemplateTests.Template>, IDisposable
{
    private const float Frame = 1f / 60;

    /// <summary>A project made from the template, with its scripts compiled.</summary>
    public sealed class Template : IAsyncLifetime
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured-platformer-");
        internal Workspace Project { get; private set; } = null!;
        internal byte[] Scripts { get; private set; } = [];

        public async Task InitializeAsync()
        {
            Project = new ProjectTemplates(Path.Combine(AppContext.BaseDirectory, "Templates"), Path.Combine(_root.FullName, "user"))
                .Create("2d-platformer", Path.Combine(_root.FullName, "game"), "Platformer");
            Scripts = (await new ScriptSources(Project).Compile(CancellationToken.None)).Assembly!;
        }

        public Task DisposeAsync()
        {
            _root.Delete(recursive: true);
            return Task.CompletedTask;
        }
    }

    private readonly Scene _scene;
    private readonly ScriptAssembly _scripts;
    private readonly ProblemReports _problems = new();
    private readonly SaveGames _games;
    private readonly string _saves = Path.Combine(Path.GetTempPath(), $"vultured-platformer-{Guid.NewGuid():N}");
    private readonly Template _template;
    private readonly Time _time = new();
    private readonly PlayerOptions _options = new();
    private SceneRuntime? _runtime;
    private InputActions? _input;

    public Platformer2DTemplateTests(Template template)
    {
        _template = template;
        _scripts = new(template.Scripts);
        _games = new(new FileSaveStorage(_saves));
        _scene = template.Project.Load("Main").Scene;
        // The labels need a window to be drawn in; the scripts do without them.
        foreach (var node in Nodes().Where(node => node.Components?.Widget is not null)) node.Components = node.Components! with { Widget = null };
    }

    public void Dispose()
    {
        _runtime?.Dispose();
        _input?.Dispose();
        _scripts.Unload();
        _games.Close();
        if (Directory.Exists(_saves)) Directory.Delete(_saves, recursive: true);
    }

    private static string Walkthrough => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "templates-input", "2d-platformer.input"));

    private Node[] Nodes() => [.. SceneEditing.Traverse(_scene.Root)];
    private Node[] Nodes(string name) => [.. Nodes().Where(node => node.Name == name)];
    private Node Player => Nodes("Lantern").Single();
    private string? Clip(Node node) => _runtime!.App.GetSpriteAnimator(node)!.Clip;

    private void Play(string script, float seconds, Action? each = null)
    {
        var devices = new ScriptedInput(script) { FixedStep = Frame };
        _input = new(devices, _template.Project.ReadInputMap(_template.Project.Settings), null, new InputHost());
        var assets = new ProjectAssets(_template.Project.Assets);
        _runtime = new(null!, _scene, null, new() { Saves = new(_games), Input = _input, Options = _options, OpenAsset = assets.Open, Problems = _problems }, isolatedWidgets: true, sharedScripts: _scripts);
        for (var frame = 0; frame < seconds / Frame; frame++)
        {
            devices.Advance(Frame);
            _input.Update(Frame);
            _time.Advance(Frame);
            _runtime.Update(_time);
            each?.Invoke();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_level_is_completed_with_every_ember(bool gamepad)
    {
        var script = gamepad
            ? Walkthrough.Replace("key D down", "stick left 1 0").Replace("key D up", "stick left 0 0").Replace("key Space", "pad A")
            : Walkthrough;
        var clips = new HashSet<string?>();
        var back = 0;
        var last = Player.Transform.Position;
        Play(script, 16.5f, () =>
        {
            clips.Add(Clip(Player));
            if (Vector3.Distance(Player.Transform.Position, last) > 2) back++;
            last = Player.Transform.Position;
        });

        Assert.Equal("Lit", Clip(Nodes("Beacon").Single()));
        Assert.True(Nodes("Beacon").Single().Children.Single().Components!.Light2D!.Enabled);
        Assert.Equal(18, Nodes("Ember").Length);
        Assert.All(Nodes("Ember"), ember => Assert.Equal("Collect", Clip(ember)));
        Assert.All(Nodes("Checkpoint"), lamp => Assert.Equal("Lit", Clip(lamp)));
        Assert.Equal(["Fall", "Idle", "Jump", "Run"], clips.Order());
        Assert.Equal(0, back);
        Assert.Empty(_problems.All);
    }

    [Fact]
    public void Thorns_send_the_player_back_to_the_start()
    {
        var farthest = 0f;
        // Without a jump the first pit ends the run.
        Play("wait 0.1; key D down; wait 4.3; key D up", 5, () => farthest = MathF.Max(farthest, Player.Transform.Position.X));
        Assert.InRange(farthest, 24, 27);
        Assert.InRange(Player.Transform.Position.X, 3, 5.5f);
        Assert.Empty(_problems.All);
    }

    [Fact]
    public void The_ground_answers_with_the_surface_its_tiles_name()
    {
        Play("wait 0.5", 0.1f);
        foreach (var map in Nodes().Where(node => node.Components?.Tilemap is not null).Select(node => node.Runtime.Tilemap!))
            map.Tileset = map.Tileset! with { Tiles = [.. map.Tileset!.Tiles.Select(tile => tile with { Surface = "Peat" })] };
        _runtime!.App.Surfaces.Types.Register("Peat", new() { Tag = "Soft" });
        for (var frame = 0; frame < 60; frame++)
        {
            _time.Advance(Frame);
            _runtime.Update(_time);
        }
        Assert.Equal("Soft", _runtime.App.Surfaces.Footstep(Player)?.Surface?.Tag);
    }

    [Fact]
    public void Fingers_have_a_stick_and_buttons_for_every_action()
    {
        // The scene as it ships: the constructor took the widgets out of the other one.
        var controls = SceneEditing.Traverse(_template.Project.Load("Main").Scene.Root).Select(node => node.Components?.Widget)
            .Where(widget => widget?.Kind is WidgetKind.TouchStick or WidgetKind.TouchButton).ToArray();
        Assert.All(controls, control => Assert.True(control!.TouchOnly));
        var actions = _template.Project.ReadInputMap(_template.Project.Settings)!.Sets.SelectMany(set => set.Actions).ToArray();
        Assert.Equal(3, actions.Length);
        foreach (var action in actions)
            Assert.Contains(action.Bindings, binding => controls.Any(control =>
                binding.Path == $"Touch/{(control!.Kind == WidgetKind.TouchStick ? "Stick" : "Button")}:{control.Control}"));
    }

    [Fact]
    public void A_short_press_just_before_landing_is_a_low_jump()
    {
        float Highest(string script)
        {
            _runtime?.Dispose();
            Player.Transform.Position = new(6, 4.2f, 0);
            var heights = new List<float>();
            Play(script, 2, () => heights.Add(Player.Transform.Position.Y));
            // From the first contact on, which is where the buffered jump begins.
            return heights.Skip(heights.FindIndex(height => height < 3.6f)).Max();
        }
        // It lands after about 0.27 s.
        var held = Highest("wait 0.2; key Space down; wait 1; key Space up");
        var tapped = Highest("wait 0.2; key Space down; wait 0.034; key Space up");
        Assert.True(tapped < held - 0.5f, $"{tapped} and {held}");
    }

    [Fact]
    public void The_player_pushes_a_crate_and_drops_through_a_plank()
    {
        var crate = Nodes("Crate")[0];
        var from = crate.Transform.Position;
        Player.Transform.Position = new(27.5f, 3, 0);
        Play("key D down; wait 1.5; key D up", 2);
        Assert.InRange(crate.Transform.Position.X, from.X + 3, 39.6f);
        Assert.Equal(from.Y, crate.Transform.Position.Y, 0.05f);

        _runtime!.Dispose();
        Player.Transform.Position = new(6, 5.1f, 0);
        var heights = new List<float>();
        Play("wait 0.5; key S down; wait 0.1; key S up", 1.2f, () => heights.Add(Player.Transform.Position.Y));
        Assert.Equal(5, heights[25], 0.05f);
        Assert.Equal(3, heights[^1], 0.05f);
    }
}
