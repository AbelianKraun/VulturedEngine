using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Logic;
using Vultured.Physics;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Avatars and shared clips in a project: the tools, the checks, references and what a build ships.</summary>
public sealed class AvatarEditingTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-avatar-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;
    private readonly Guid _tall;

    public AvatarEditingTests()
    {
        _project = new(_path);
        _project.Initialize("Moves", demo: false);
        Save("Man.glb", RagdollHumanoid.Create(Vector4.One));
        Save("Tall.glb", HumanoidFigure.Lanky.Create());
        _assets = new(_project.Assets);
        var id = Guid.Empty;
        // A model without clips gets no Animator by itself.
        _project.Edit("Main", null, scene =>
        {
            var node = _assets.Instantiate(scene, "Tall.glb");
            node.Components = (node.Components ?? new()) with { Animator = new() { Asset = "Tall.glb" } };
            return id = node.Id;
        });
        _tall = id;
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private void Save(string name, ImportedModel model) => File.WriteAllBytes(Path.Combine(_project.Assets, name), GltfWriter.Write(model, new() { Container = GltfContainer.Glb }).Main);

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);

    private Task<JsonElement> SetAnimator(object settings) => Call("component_set", new { scene = "Main", nodeId = _tall, component = "animator", settings });

    private string[] Problems() => [.. ProjectScan.Run(_project, []).Where(problem => problem.Source == ProblemSource.Assets).Select(problem => $"{problem.Asset}: {problem.Message}")];

    [Fact]
    public async Task An_avatar_is_made_corrected_and_checked()
    {
        var made = await Call("avatar_create", new { model = "Tall.glb" });
        Assert.Equal("Tall.avatar", made.GetProperty("asset").GetString());
        Assert.Equal("Tall.avatar", _assets.ImportSettings("Tall.glb").Avatar);
        Assert.Equal(0, made.GetProperty("problems").GetArrayLength());
        Assert.NotNull(_assets.Read("Tall.glb").Avatar);
        Assert.Empty(Problems());

        await Call("avatar_set", new { asset = "Tall.avatar", pose = "Rest", bones = new { LeftFoot = (string?)null } });
        Assert.Contains(Problems(), problem => problem.StartsWith("Tall.avatar: ") && problem.Contains("no T-pose"));
        Assert.Null(_assets.Read("Tall.glb").Avatar!.Find(HumanoidBone.LeftFoot));
        await Call("avatar_set", new { asset = "Tall.avatar", pose = "TPose", bones = new { LeftLowerLeg = (string?)null } });
        Assert.Contains(Problems(), problem => problem.StartsWith("Tall.avatar: ") && problem.Contains("left lower leg"));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("avatar_set", new { asset = "Tall.avatar", bones = new { Head = "Skull" } }));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("avatar_set", new { asset = "Tall.avatar", bones = new { Tail = "head" } }));

        // The avatar of another skeleton on a model.
        _assets.SetAvatar("Man.glb", "Tall.avatar");
        Assert.Contains(Problems(), problem => problem.StartsWith("Man.glb: Tall.avatar: "));
        Assert.Null(_assets.Read("Man.glb").Avatar);
        File.Delete(Path.Combine(_project.Assets, "Tall.avatar"));
        Assert.Contains(Problems(), problem => problem.StartsWith("Man.glb: ") && problem.Contains("missing"));
    }

    [Fact]
    public async Task An_animator_takes_shared_clips_and_refuses_the_ones_that_cannot_play()
    {
        var library = (await Call("animation_library", new { })).GetProperty("clips").EnumerateArray().Select(clip => clip.GetProperty("name").GetString()).ToArray();
        Assert.Contains("Man.glb#Walk", library);
        await SetAnimator(new { clip = "Man.glb#Walk", layers = new[] { new { name = "Arms", motion = "Man.glb#Idle" } } });
        await Assert.ThrowsAnyAsync<Exception>(() => SetAnimator(new { clip = "Man.glb#Fly" }));
        await Assert.ThrowsAnyAsync<Exception>(() => SetAnimator(new { clip = "Walk" }));
        Assert.Equal("Man.glb#Walk", SceneEditing.Find(_project.Load("Main").Scene, _tall).Components!.Animator!.Clip);

        // A crate is no character.
        Save("Crate.glb", new("Crate", [new("Crate", default, Quaternion.Identity, Vector3.One, -1, [], 0, -1)], [0], [new("Crate", [new(MeshData.Cube(), -1)])], [], [], [], []));
        await Assert.ThrowsAnyAsync<Exception>(() => SetAnimator(new { asset = "Crate.glb", clip = "Man.glb#Walk", layers = (object?)null }));
    }

    [Fact]
    public async Task A_controller_plays_them_and_is_checked_with_them()
    {
        _assets.WriteAnimatorController("Moves.animator", new() { PreviewModel = "Tall.glb", Base = new() { States = [new() { Name = "Walk", Clip = "Man.glb#Walk" }] } }, overwrite: false);
        Assert.Empty(Problems());
        _assets.WriteAnimatorController("Moves.animator", new() { PreviewModel = "Tall.glb", Base = new() { States = [new() { Name = "Walk", Clip = "Man.glb#Fly" }] } }, overwrite: true);
        Assert.Contains(Problems(), problem => problem.Contains("Fly"));
        await SetAnimator(new { controller = "Moves.animator" });
    }

    [Fact]
    public async Task A_build_ships_the_models_that_the_clips_come_from()
    {
        await SetAnimator(new { clip = "Man.glb#Walk" });
        string[] Shipped() => [.. BuildExport.Requested(_project, _assets, [_project.Load("Main")], [], []).Select(static asset => asset.Key)];
        Assert.Contains("Man.glb", Shipped());
        await SetAnimator(new { clip = (string?)null });
        Assert.DoesNotContain("Man.glb", Shipped());
        _assets.WriteAnimatorController("Moves.animator", new() { Base = new() { States = [new() { Name = "Walk", Clip = "Man.glb#Walk" }] } }, overwrite: false);
        Assert.Contains("Man.glb", Shipped());
        File.Delete(Path.Combine(_project.Assets, "Moves.animator"));
        Directory.CreateDirectory(Path.Combine(_project.Assets, "Scripts"));
        File.WriteAllText(Path.Combine(_project.Assets, "Scripts", "Walk.cs"), "class Walk { string Clip = \"Man.glb#Walk\"; }");
        Assert.Contains("Man.glb", Shipped());
    }

    [Fact]
    public void A_graph_that_plays_a_shared_clip_ships_its_model()
    {
        var play = new GraphPart(typeof(PlayAnimation).FullName!) { Fields = new() { ["Motion"] = "Man.glb#Walk" } };
        _assets.WriteGraph("Guard.behaviourtree", new BehaviourTreeGraph { Root = 1, Nodes = [new(1, TreeNodeKind.Task) { Task = play }] }, overwrite: false);
        Assert.Contains("Man.glb", BuildExport.Requested(_project, _assets, [_project.Load("Main")], [], []).Select(static asset => asset.Key));
    }

    [Fact]
    public async Task The_get_up_clips_and_the_tasks_of_a_graph_ship_and_follow_the_model_they_name()
    {
        await Call("component_set", new { scene = "Main", nodeId = _tall, component = "characterRagdoll", settings = new { faceUpClip = "Man.glb#Walk", faceDownClip = "Own" } });
        Assert.Contains("Man.glb", BuildExport.Requested(_project, _assets, [_project.Load("Main")], [], []).Select(static asset => asset.Key));
        var play = new GraphPart(typeof(PlayAnimation).FullName!) { Fields = new() { ["Motion"] = "Man.glb#Walk" } };
        _assets.WriteGraph("Guard.behaviourtree", new BehaviourTreeGraph { Root = 1, Nodes = [new(1, TreeNodeKind.Task) { Task = play }] }, overwrite: false);
        Directory.CreateDirectory(Path.Combine(_project.Assets, "Models"));
        await Call("asset_move", new { asset = "Man.glb", destination = "Models/Man.glb" });
        var ragdoll = SceneEditing.Find(_project.Load("Main").Scene, _tall).Components!.CharacterRagdoll!;
        Assert.Equal(("Models/Man.glb#Walk", "Own"), (ragdoll.FaceUpClip, ragdoll.FaceDownClip));
        Assert.Equal("Models/Man.glb#Walk", (string?)Assert.Single(new ProjectAssets(_project.Assets).ReadGraph("Guard.behaviourtree").Parts).Fields!["Motion"]);
    }

    [Fact]
    public async Task The_avatar_goes_with_the_model_into_a_build()
    {
        await Call("avatar_create", new { model = "Tall.glb" });
        Assert.Equal(["Tall.avatar"], _assets.CookDependencies("Tall.glb"));
        File.Delete(Path.Combine(_project.Assets, "Tall.avatar"));
        Assert.Empty(_assets.CookDependencies("Tall.glb"));
    }

    [Fact]
    public async Task A_move_of_the_model_or_the_avatar_keeps_the_names()
    {
        await Call("avatar_create", new { model = "Tall.glb" });
        await SetAnimator(new { clip = "Man.glb#Walk" });
        _assets.WriteAnimatorController("Moves.animator", new() { PreviewModel = "Tall.glb", Base = new() { States = [new() { Name = "Walk", Clip = "Man.glb#Walk" }] } }, overwrite: false);
        Directory.CreateDirectory(Path.Combine(_project.Assets, "Models"));
        await Call("asset_move", new { asset = "Man.glb", destination = "Models/Man.glb" });
        await Call("asset_move", new { asset = "Tall.avatar", destination = "Models/Tall.avatar" });
        await Call("asset_move", new { asset = "Tall.glb", destination = "Models/Tall.glb" });
        var assets = new ProjectAssets(_project.Assets);
        Assert.Equal("Models/Man.glb#Walk", SceneEditing.Find(_project.Load("Main").Scene, _tall).Components!.Animator!.Clip);
        Assert.Equal("Models/Man.glb#Walk", assets.ReadAnimatorController("Moves.animator").Base.States[0].Clip);
        Assert.Equal("Models/Tall.avatar", assets.ImportSettings("Models/Tall.glb").Avatar);
        Assert.Equal("Models/Tall.glb", assets.ReadAvatar("Models/Tall.avatar").Model);
        Assert.Empty(Problems());
    }

    [Fact]
    public async Task A_bake_is_a_model_whose_clip_is_shared()
    {
        await Call("avatar_create", new { model = "Tall.glb" });
        _assets.SetAnimationEvents("Man.glb", "Walk", [new("step", 0.25f)]);
        var baked = await Call("animation_bake", new { clip = "Man.glb#Walk", model = "Tall.glb", name = "Tall walk" });
        var key = baked.GetProperty("asset").GetString()!;
        Assert.Equal("Tall_Tall_walk.glb", key);
        Assert.Equal("Tall.avatar", _assets.ImportSettings(key).Avatar);
        var clip = Assert.Single(_assets.Read(key).Animations);
        Assert.Equal(("Tall walk", "step"), (clip.Name, Assert.Single(clip.Events).Name));
        await SetAnimator(new { clip = $"{key}#Tall walk" });
        await Assert.ThrowsAnyAsync<Exception>(() => Call("animation_bake", new { clip = "Man.glb#Walk", model = "Tall.glb", asset = "Tall.glb" }));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("animation_bake", new { clip = "Man.glb#Walk", model = "Tall.glb", asset = "Walk.fbx" }));
    }

    [Fact]
    public void A_file_that_is_no_avatar_is_an_import_problem()
    {
        File.WriteAllText(Path.Combine(_project.Assets, "Broken.avatar"), """{ "bones": [{ "part": "Hips", "bone": "" }] }""");
        Assert.Contains(_assets.UnreadableAssets(), static entry => entry.Asset == "Broken.avatar");
    }
}
