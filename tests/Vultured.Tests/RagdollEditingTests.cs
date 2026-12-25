using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Physics;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>The ragdoll wizard's commands, its asset in a project and in exported builds.</summary>
public sealed class RagdollEditingTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-ragdoll-project-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;
    private readonly Guid _man;

    public RagdollEditingTests()
    {
        _project = new(_path);
        _project.Initialize("Fighters", demo: false);
        File.WriteAllBytes(Path.Combine(_project.Assets, "Man.glb"), GltfWriter.Write(RagdollHumanoid.Create(Vector4.One), new() { Container = GltfContainer.Glb }).Main);
        _assets = new(_project.Assets);
        _man = Add();
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private Guid Add()
    {
        var id = Guid.Empty;
        _project.Edit("Main", null, scene => id = _assets.Instantiate(scene, "Man.glb").Id);
        return id;
    }

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);

    private RagdollSettings Saved() => SceneEditing.Find(_project.Load("Main").Scene, _man).Components!.CharacterRagdoll!;

    [Fact]
    public async Task Unsaved_changes_of_a_ragdoll_survive_another_one_and_a_write_from_outside()
    {
        await Call("ragdoll_create", new { scene = "Main", nodeId = _man, asset = "A.ragdoll" });
        var a = _assets.ReadRagdoll("A.ragdoll");
        var b = a with { SelfCollision = !a.SelfCollision };
        var drafts = new RagdollDrafts();
        var (first, second) = (new DateTime(2026, 1, 1), new DateTime(2026, 1, 2));
        var edited = a.With(a.Bones[0] with { Mass = 42 });

        Assert.Same(a, drafts.Open("A.ragdoll", first, () => a, out _));
        drafts.Set("A.ragdoll", edited);
        Assert.Same(b, drafts.Open("B.ragdoll", first, () => b, out _));
        Assert.Same(edited, drafts.Open("A.ragdoll", first, () => a, out var conflict));
        Assert.False(conflict);
        Assert.Equal("A.ragdoll", Assert.Single(drafts.Unsaved()).Key);

        // Someone else writes both files: the changed draft stays, the other follows.
        Assert.Same(edited, drafts.Open("A.ragdoll", second, () => b, out conflict));
        Assert.True(conflict);
        Assert.Same(b, drafts.Saved("A.ragdoll"));
        Assert.Same(a, drafts.Open("B.ragdoll", second, () => a, out conflict));
        Assert.False(conflict);

        drafts.Forget("A.ragdoll");
        Assert.Empty(drafts.Unsaved());
        Assert.Same(a, drafts.Open("A.ragdoll", second, () => a, out _));
    }

    [Fact]
    public async Task The_wizard_makes_an_asset_that_can_be_corrected_and_tuned()
    {
        var bones = (await Call("ragdoll_bones", new { asset = "Man.glb" })).GetProperty("bones");
        Assert.Equal("LowerArm.L", bones.EnumerateObject().Single(entry => entry.Name.Equals("leftLowerArm", StringComparison.OrdinalIgnoreCase)).Value.GetString());

        await Call("ragdoll_create", new { scene = "Main", nodeId = _man, mass = 70 });
        Assert.Equal("Man.ragdoll", Saved().Profile);
        var made = _assets.ReadRagdoll("Man.ragdoll");
        Assert.Equal((12, 70f), (made.Bones.Length, MathF.Round(made.Bones.Sum(static bone => bone.Mass))));

        await Call("ragdoll_set", new { asset = "Man.ragdoll", bone = "Head", body = new { mass = 6 }, joint = new { swingY = 10 }, passThrough = "UpperArm.L" });
        var tuned = _assets.ReadRagdoll("Man.ragdoll");
        Assert.Equal((6f, 10f, made.Find("Head")!.Radius), (tuned.Find("Head")!.Mass, tuned.Find("Head")!.Joint!.SwingY, tuned.Find("Head")!.Radius));
        Assert.False(tuned.Collides("UpperArm.L", "Head"));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("ragdoll_set", new { asset = "Man.ragdoll", bone = "Head", joint = new { swingY = 200 } }));

        // Again with the mapping corrected: the file is the same, the head is gone.
        await Call("component_set", new { scene = "Main", nodeId = _man, component = "characterRagdoll", settings = new { knockdownImpulse = 40 } });
        await Call("ragdoll_create", new { scene = "Main", nodeId = _man, bones = new { Head = (string?)null } });
        Assert.Equal(("Man.ragdoll", 40f), (Saved().Profile, Saved().KnockdownImpulse));
        Assert.Null(_assets.ReadRagdoll("Man.ragdoll").Find("Head"));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("ragdoll_create", new { scene = "Main", nodeId = _man, bones = new { Nose = "Head" } }));
    }

    [Fact]
    public async Task Another_character_does_not_write_over_a_ragdoll_in_use()
    {
        await Call("ragdoll_create", new { scene = "Main", nodeId = _man });
        var other = Add();
        await Call("ragdoll_create", new { scene = "Main", nodeId = other });
        Assert.Equal("Man_2.ragdoll", SceneEditing.Find(_project.Load("Main").Scene, other).Components!.CharacterRagdoll!.Profile);
        Assert.Equal("Man.ragdoll", Saved().Profile);
    }

    [Fact]
    public async Task A_build_ships_it_and_a_web_export_warns()
    {
        await Call("ragdoll_create", new { scene = "Main", nodeId = _man });
        var scenes = new[] { _project.Load("Main") };
        Assert.Contains("Man.ragdoll", BuildExport.Requested(_project, _assets, scenes, [], []).Select(static asset => asset.Key));
        Assert.Contains(BuildReport.WebWarnings(scenes[0]), warning => warning.Feature == "Ragdoll" && warning.NodeId == _man);
        File.WriteAllText(Path.Combine(_project.Assets, "Broken.ragdoll"), "{}");
        Assert.Contains(_assets.UnreadableAssets(), static entry => entry.Asset == "Broken.ragdoll");
    }

    [Fact]
    public async Task A_move_of_the_file_changes_the_component()
    {
        await Call("ragdoll_create", new { scene = "Main", nodeId = _man });
        await Call("asset_move", new { asset = "Man.ragdoll", destination = "Fighter.ragdoll" });
        Assert.Equal("Fighter.ragdoll", Saved().Profile);
    }
}
