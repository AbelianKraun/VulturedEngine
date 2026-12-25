using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Animator controllers in a project: the steps of the Animator window, the tools, the Problems list, what names them and what a build carries.</summary>
public sealed class AnimatorControllerEditingTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-animator-controller-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public AnimatorControllerEditingTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Animator", demo: false);
        _project.CreateScene("Level", demo: false);
        _assets = new ProjectAssets(_project.Assets);
        File.WriteAllBytes(_assets.TextureFile("ribbon.glb"), SkinnedGltfFixture.Glb());
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private async Task<JsonElement> Call(string tool, object args) =>
        JsonSerializer.SerializeToElement(await new EditorTools(_project).Execute(tool, JsonSerializer.SerializeToElement(args), default), Workspace.Json);

    private static object Machine(string clip) => new
    {
        states = new object[] { new { name = "Rest" }, new { name = "Bend", clip, position = new { x = 200, y = 40 } } },
        transitions = new object[] { new { from = "Rest", to = "Bend", conditions = new[] { new { parameter = "go", @is = "On" } } } },
    };

    private Task<JsonElement> Write(string clip = "Bend") => Call("animator_controller_set", new
    {
        asset = "Hero.animator",
        settings = new { previewModel = "ribbon.glb", parameters = new[] { new { name = "go", kind = "Trigger" } }, @base = Machine(clip) },
    });

    private static readonly AnimatorController Nested = new()
    {
        Parameters = [new() { Name = "speed" }, new() { Name = "grounded", Kind = AnimatorParameterKind.Bool }],
        Base = new()
        {
            Entry = "Air",
            States = [new() { Name = "Idle" }, new() { Name = "Air", Machine = new() { Entry = "Fall", States = [new() { Name = "Rise" }, new() { Name = "Fall" }],
                Transitions = [new() { From = "Rise", To = "Fall", ExitTime = 1 }] } }],
            Transitions = [new() { From = "Idle", To = "Air/Rise", Conditions = [new() { Parameter = "speed", Is = AnimatorComparison.Greater, Value = 1 }] },
                new() { From = "Air/Fall", To = "Idle", ExitTime = 1 }, new() { From = "Air", To = "Idle", Conditions = [new() { Parameter = "grounded", Is = AnimatorComparison.On }] }],
        },
    };

    [Fact]
    public void A_renamed_state_keeps_the_transitions_of_every_machine_around_it()
    {
        var renamed = AnimatorControllerEditing.RenameState(Nested, new(0, "Air"), "Rise", "Up");
        renamed.Validate();
        Assert.Equal(("Air/Up", "Up"), (renamed.Base.Transitions[0].To, renamed.Base.States[1].Machine!.Transitions[0].From));
        renamed = AnimatorControllerEditing.RenameState(renamed, new(0), "Air", "Sky");
        renamed.Validate();
        Assert.Equal(("Sky", "Sky/Up", "Sky/Fall", "Sky"), (renamed.Base.Entry, renamed.Base.Transitions[0].To, renamed.Base.Transitions[1].From, renamed.Base.Transitions[2].From));
        Assert.Throws<ArgumentException>(() => AnimatorControllerEditing.RenameState(renamed, new(0), "Sky", "Idle"));
        Assert.Throws<ArgumentException>(() => AnimatorControllerEditing.RenameState(renamed, new(0), "Sky", "A/B"));
    }

    [Fact]
    public void A_place_nobody_set_is_the_base_machine()
    {
        Assert.Equal(new MachinePlace(0), default);
        Assert.Same(Nested.Base, AnimatorControllerEditing.Machine(Nested, default));
        Assert.Same(Nested.Base.States[1].Machine, AnimatorControllerEditing.Machine(Nested, default(MachinePlace).Into("Air")));
        Assert.Null(AnimatorControllerEditing.Machine(Nested, new(1)));
    }

    [Fact]
    public void A_removed_state_takes_its_transitions_along()
    {
        var without = AnimatorControllerEditing.RemoveState(Nested, new(0, "Air"), "Fall");
        without.Validate();
        Assert.Equal((2, 0, null), (without.Base.Transitions.Length, without.Base.States[1].Machine!.Transitions.Length, without.Base.States[1].Machine!.Entry));
        without = AnimatorControllerEditing.RemoveState(Nested, new(0), "Air");
        without.Validate();
        Assert.Equal((0, null), (without.Base.Transitions.Length, without.Base.Entry));
    }

    [Fact]
    public void Parameters_change_with_what_reads_them()
    {
        var renamed = AnimatorControllerEditing.RenameParameter(Nested, "speed", "pace");
        renamed.Validate();
        Assert.Equal("pace", renamed.Base.Transitions[0].Conditions[0].Parameter);
        var kind = AnimatorControllerEditing.ChangeKind(renamed, "pace", AnimatorParameterKind.Trigger);
        kind.Validate();
        Assert.Equal(AnimatorComparison.On, kind.Base.Transitions[0].Conditions[0].Is);
        var removed = AnimatorControllerEditing.RemoveParameter(kind, "pace");
        removed.Validate();
        Assert.Empty(removed.Base.Transitions[0].Conditions);

        var blend = AnimatorControllerEditing.AddState(Nested, new(0), new() { Name = "Idle", Blend = new() { Points = [new() { Clip = "Walk" }] } }, out var name);
        blend.Validate();
        Assert.Equal("Idle 2", name);
        Assert.Throws<ArgumentException>(() => AnimatorControllerEditing.RemoveParameter(blend, "speed"));
        Assert.Throws<ArgumentException>(() => AnimatorControllerEditing.ChangeKind(blend, "speed", AnimatorParameterKind.Bool));
    }

    [Fact]
    public void Transitions_trade_places_with_those_of_the_same_state()
    {
        var controller = AnimatorControllerEditing.AddTransition(Nested, new(0), "Idle", "Air", out var number);
        controller.Validate();
        Assert.Equal(3, number);
        controller = AnimatorControllerEditing.MoveTransition(controller, new(0), number, earlier: true, out var moved);
        Assert.Equal((0, "Air", "Air/Rise"), (moved, controller.Base.Transitions[0].To, controller.Base.Transitions[3].To));
        Assert.Equal(2, AnimatorControllerEditing.RemoveTransition(controller, new(0), 0).Base.Transitions.Count(transition => transition.From != "Idle"));
        Assert.Equal(["Idle", "Air", "Air/Rise", "Air/Fall"], AnimatorControllerEditing.Paths(controller.Base));
    }

    [Fact]
    public async Task The_tools_write_a_controller_change_part_of_it_and_refuse_what_is_wrong()
    {
        var written = await Write();
        Assert.Equal(["Rest", "Bend"], written.GetProperty("states")[0].GetProperty("names").EnumerateArray().Select(name => name.GetString()));
        Assert.Empty(written.GetProperty("problems").EnumerateArray());
        await Call("animator_controller_set", new { asset = "Hero.animator", settings = new { layers = new object[] { new { name = "Arms", weight = 0.5, machine = Machine("Bend") } } } });
        var controller = _assets.ReadAnimatorController("Hero.animator");
        Assert.Equal((0.5f, new Vector2(200, 40), 1f, true, 0.2f), (controller.Layers[0].Weight, controller.Base.States[1].Position, controller.Base.States[1].Speed, controller.Base.States[1].Loop, controller.Base.Transitions[0].Duration));

        await Assert.ThrowsAnyAsync<Exception>(() => Call("animator_controller_set", new { asset = "Hero.animator", settings = new { @base = new { entry = "Nowhere", states = Array.Empty<object>() } } }));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("animator_controller_set", new { asset = "Hero.json", settings = new { } }));
        Assert.Equal("Rest", (await Call("animator_controller_read", new { asset = "Hero.animator" })).GetProperty("controller").GetProperty("base").GetProperty("states")[0].GetProperty("name").GetString());
    }

    private async Task<Guid> Character(string? controller = "Hero.animator")
    {
        var id = (await Call("asset_instantiate", new { scene = "Level", asset = "ribbon.glb" })).GetProperty("changed").GetProperty("id").GetGuid();
        await Call("component_set", new { scene = "Level", nodeId = id, component = "animator", settings = new { controller } });
        return id;
    }

    [Fact]
    public async Task The_component_takes_a_controller_and_refuses_one_that_is_not_there()
    {
        await Write();
        var id = await Character();
        var node = SceneEditing.Find(_project.Load("Level").Scene, id);
        Assert.Equal("Hero.animator", node.Components!.Animator!.Controller);
        await Assert.ThrowsAnyAsync<Exception>(() => Character("Gone.animator"));
    }

    [Fact]
    public async Task Problems_list_missing_clips_and_states_nothing_leads_to_without_stopping_play()
    {
        await Write("Ghost");
        var controller = _assets.ReadAnimatorController("Hero.animator");
        _assets.WriteAnimatorController("Hero.animator", AnimatorControllerEditing.AddState(controller, new(0), new() { Name = "Lost" }, out _), overwrite: true);
        // The same clips for a character whose model is not the one the file was checked with.
        _assets.WriteAnimatorController("Other.animator", controller with { PreviewModel = null }, overwrite: false);
        var id = await Character("Other.animator");

        var problems = ProjectScan.Run(_project, []);
        Assert.Equal(2, problems.Count(problem => problem.Asset == "Hero.animator"));
        Assert.Contains(problems, problem => problem.Asset == "Hero.animator" && problem.Message.Contains("Base/Bend") && problem.Message.Contains("'Ghost'"));
        Assert.Contains(problems, problem => problem.Asset == "Hero.animator" && problem.Message.Contains("Base/Lost") && problem.Message.Contains("No transition"));
        Assert.Contains(problems, problem => problem.Scene == "Level" && problem.NodeId == id && problem.Message.Contains("'Ghost'"));
        Assert.DoesNotContain(problems, problem => problem.BlocksPlay);

        File.WriteAllText(_assets.TextureFile("Hero.animator"), "{ broken");
        Assert.Contains(ProjectScan.Import(_assets), problem => problem.Asset == "Hero.animator" && problem.Level == LogLevel.Error);
    }

    [Fact]
    public async Task What_names_a_controller_or_its_model_follows_them_and_a_build_carries_it()
    {
        await Write();
        var id = await Character();
        _assets.MoveAsset("Hero.animator", "Moves.animator");
        _assets.NewFolder("", "Models");
        _assets.MoveAsset("ribbon.glb", "Models/ribbon.glb");
        var scene = _project.Load("Level");
        Assert.Equal("Moves.animator", SceneEditing.Find(scene.Scene, id).Components!.Animator!.Controller);
        Assert.Equal("Models/ribbon.glb", _assets.ReadAnimatorController("Moves.animator").PreviewModel);
        Assert.Empty(_assets.MissingReferences());

        _assets.WriteAnimatorController("Spare.animator", new(), overwrite: false);
        var shipped = BuildExport.Requested(_project, _assets, [scene], [], []).Select(asset => asset.Key).ToArray();
        // A script can load the spare one by its key.
        Assert.Contains("Moves.animator", shipped);
        Assert.Contains("Spare.animator", shipped);
    }

    [Fact]
    public void A_chosen_transition_stays_chosen_only_while_it_is_there()
    {
        var before = new AnimatorController
        {
            Base = new()
            {
                States = [new() { Name = "Idle" }, new() { Name = "Run" }],
                Transitions = [new() { From = "Idle", To = "Run", ExitTime = 1 }, new() { From = "Run", To = "Idle", ExitTime = 1 }, new() { From = "Idle", To = "Idle", ExitTime = 1 }],
            },
        };
        Assert.Null(AnimatorControllerEditing.SameTransition(before, AnimatorControllerEditing.RemoveTransition(before, default, 2), default, 2));
        Assert.Equal(1, AnimatorControllerEditing.SameTransition(before, AnimatorControllerEditing.RemoveTransition(before, default, 0), default, 2));
        Assert.Equal(2, AnimatorControllerEditing.SameTransition(before, AnimatorControllerEditing.MoveTransition(before, default, 0, earlier: false, out _), default, 0));
        Assert.Equal(0, AnimatorControllerEditing.SameTransition(before, AnimatorControllerEditing.ChangeTransition(before, default, 0, item => item with { Duration = .5f }), default, 0));
        Assert.Equal([(false, true), (false, false), (true, false)], Enumerable.Range(0, 3).Select(number =>
            (AnimatorControllerEditing.CanMove(before.Base, number, earlier: true), AnimatorControllerEditing.CanMove(before.Base, number, earlier: false))));
    }

    [Fact]
    public void A_new_controller_starts_with_the_model_standing()
    {
        var starter = AnimatorControllerEditing.Starter("hero.glb", ["Run", "Stand idle"]);
        starter.Validate();
        Assert.Equal(("Stand idle", "hero.glb"), (starter.Base.States[0].Clip, starter.PreviewModel));
        AnimatorControllerEditing.Starter(null, []).Validate();
    }
}
