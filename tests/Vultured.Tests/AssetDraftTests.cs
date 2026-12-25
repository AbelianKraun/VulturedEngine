using System.Text.Json.Nodes;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>What the Asset tab holds of a file while the file can change under it.</summary>
public sealed class AssetDraftTests
{
    private static readonly SurfaceType Stone = new();

    private static AssetDraft<SurfaceType> Open(SurfaceType saved)
    {
        var draft = new AssetDraft<SurfaceType>(static type => type.ToJson());
        draft.Open(saved);
        return draft;
    }

    [Fact]
    public void A_draft_without_edits_follows_the_file()
    {
        var draft = Open(Stone);
        Assert.False(draft.Edited);
        var newer = Stone with { Tint = new(1, 0, 0, 1) };
        draft.Follow(newer);
        Assert.Equal(newer, draft.Value);
        Assert.False(draft.Edited || draft.ChangedOnDisk);
    }

    [Fact]
    public void A_draft_with_edits_keeps_them_and_tells_that_the_file_changed()
    {
        var draft = Open(Stone);
        var mine = Stone with { Tint = new(0, 1, 0, 1) };
        draft.Value = mine;
        draft.Follow(Stone);
        Assert.True(draft is { Edited: true, ChangedOnDisk: false });

        var theirs = Stone with { Tint = new(1, 0, 0, 1) };
        draft.Follow(theirs);
        Assert.Equal(mine, draft.Value);
        Assert.True(draft.ChangedOnDisk);

        // The file went back, or came to hold the same as the draft: there is nothing to lose any more.
        draft.Follow(Stone);
        Assert.False(draft.ChangedOnDisk);
        draft.Follow(mine);
        Assert.False(draft.Edited || draft.ChangedOnDisk);

        draft.Value = Stone;
        draft.Follow(theirs);
        draft.Open(theirs);
        Assert.False(draft.Edited || draft.ChangedOnDisk);
    }

    [Fact]
    public void Writing_a_part_of_a_draft_leaves_the_rest_an_edit()
    {
        var draft = Open(Stone);
        draft.Value = Stone with { Tint = new(0, 1, 0, 1) };
        var written = Stone with { Tint = new(0, 0, 1, 1) };
        draft.Rebase(written);
        draft.Follow(written);
        Assert.True(draft is { Edited: true, ChangedOnDisk: false });
    }

    [Fact]
    public void A_material_that_changes_in_place_is_an_edit_and_says_what_is_out_of_range()
    {
        var draft = new AssetDraft<JsonObject>(static material => ProjectAssets.MaterialDocument(ProjectAssets.ParseMaterial(material)).ToJsonString());
        draft.Open(ProjectAssets.DescribeMaterial(new SurfaceSettings()));
        static void Validate(JsonObject material) => ProjectAssets.ValidateValues(ProjectAssets.ParseMaterial(material));
        Assert.False(draft.Edited);
        Assert.Null(draft.Problem(Validate));

        draft.Value!["roughness"] = 5;
        Assert.True(draft.Edited);
        Assert.Contains("roughness", draft.Problem(Validate));
        draft.Value["roughness"] = 0.25f;
        Assert.Null(draft.Problem(Validate));
    }

    [Fact]
    public void A_number_too_large_for_a_file_is_a_problem_of_the_draft()
    {
        var material = new AssetDraft<JsonObject>(static material => ProjectAssets.MaterialDocument(ProjectAssets.ParseMaterial(material)).ToJsonString());
        material.Open(ProjectAssets.DescribeMaterial(new SurfaceSettings()));
        material.Value!["roughness"] = JsonValue.Create(float.PositiveInfinity);
        Assert.True(material.Edited);
        Assert.NotNull(material.Problem(static value => ProjectAssets.ValidateValues(ProjectAssets.ParseMaterial(value))));

        var stone = Open(Stone);
        stone.Value = Stone with { Tint = new(float.PositiveInfinity, 0, 0, 1) };
        Assert.True(stone.Edited);
        Assert.NotNull(stone.Problem(static _ => { }));
        stone.Follow(Stone with { Tint = new(1, 0, 0, 1) });
        Assert.True(stone.ChangedOnDisk);
        stone.Value = Stone;
        Assert.Null(stone.Problem(static _ => { }));
    }

    [Fact]
    public void Import_settings_are_checked_before_they_are_saved()
    {
        Assert.Throws<ArgumentException>(() => ProjectAssets.ValidateImportSettings("beep.wav", new() { NormalMap = true }));
        ProjectAssets.ValidateImportSettings("brick.png", new() { NormalMap = true });
    }

    [Fact]
    public void The_state_of_the_assets_changes_with_a_file_and_not_with_a_script()
    {
        var folder = Directory.CreateTempSubdirectory("vultured-asset-state-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "a.wgsl"), "1");
            var before = ProjectScan.State(folder.FullName);
            File.WriteAllText(Path.Combine(folder.FullName, "Door.cs"), "class Door;");
            Assert.Equal(before, ProjectScan.State(folder.FullName));
            File.WriteAllText(Path.Combine(folder.FullName, "a.wgsl"), "12");
            Assert.NotEqual(before, ProjectScan.State(folder.FullName));
        }
        finally { folder.Delete(recursive: true); }
    }
}
