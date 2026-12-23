using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>The mixer and compressed sounds in a project: the panel's edits, the tools and what a build carries.</summary>
public sealed class AudioEditingTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-audio-editing-").FullName;
    private readonly Workspace _project;

    public AudioEditingTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Sounds", demo: false);
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    [Fact]
    public void Renaming_and_removing_a_bus_keeps_the_mixer_whole()
    {
        var mixer = MixerEditing.Add(new(), AudioMixer.SfxBus, out var name);
        mixer = MixerEditing.Change(mixer, AudioMixer.MusicBus, bus => bus with { Ducking = [new() { By = name }] });
        mixer = MixerEditing.ChangeState(MixerEditing.AddSnapshot(mixer, out var snapshot), snapshot, name, new() { Volume = 0.5f });

        mixer = MixerEditing.Rename(mixer, name, "Steps");
        mixer = MixerEditing.Rename(mixer, AudioMixer.SfxBus, "Effects");

        mixer.Validate();
        Assert.Equal(["Master", "Music", "Effects", "Steps", "Voice", "UI"], MixerEditing.Tree(mixer).Select(row => row.Bus.Name));
        Assert.Equal("Steps", mixer.Buses.Single(bus => bus.Name == "Music").Ducking.Single().By);
        Assert.Equal(0.5f, mixer.Snapshots.Single().Buses["Steps"].Volume);
        Assert.Throws<ArgumentException>(() => MixerEditing.Rename(mixer, "Steps", "Music"));

        mixer = MixerEditing.Remove(mixer, "Effects");
        Assert.Equal("Master", mixer.Buses.Single(bus => bus.Name == "Steps").Parent);
        mixer = MixerEditing.Remove(mixer, "Steps");
        mixer.Validate();
        Assert.Empty(mixer.Buses.Single(bus => bus.Name == "Music").Ducking);
        Assert.Empty(mixer.Snapshots.Single().Buses);
    }

    [Fact]
    public async Task The_tools_change_the_mixer_that_a_build_hands_to_the_game()
    {
        var mixer = await Call("project_audio", new { });
        Assert.Equal(5, mixer.GetProperty("buses").GetArrayLength());

        var changed = MixerEditing.Change(mixer.Deserialize<AudioMixerSettings>(Workspace.Json)!, AudioMixer.MusicBus, bus => bus with { Volume = 0.25f, LowPass = 800 });
        await Call("project_audio_set", new { settings = JsonSerializer.SerializeToElement(changed, Workspace.Json) });

        var project = new Workspace(_path).Settings;
        var manifest = JsonSerializer.Deserialize<PlayerSettings>(JsonSerializer.Serialize(
            new PlayerSettings("Sounds", "Main", ["Main"], "1.0", project.Window, Audio: project.Audio), Workspace.Json), Workspace.Json)!;
        using var device = new AudioDevice(output: false);
        device.Start(manifest.Audio, null);
        Assert.Equal((0.25f, 800), (device.Mixer[AudioMixer.MusicBus].Volume, device.Mixer[AudioMixer.MusicBus].LowPass));

        await Call("project_audio_set", new { });
        Assert.Null(new Workspace(_path).Settings.Audio);
    }

    [Fact]
    public async Task A_mixer_that_does_not_hold_together_is_refused()
    {
        var error = await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("project_audio_set", new { settings = new { buses = new[] { new { name = "Music" } } } }));
        Assert.Contains("Master", error.Message);
        Assert.Null(new Workspace(_path).Settings.Audio);
    }

    /// <summary>What <see cref="BuildExport"/> puts beside the player: the file as it is, which the player decodes while it plays.</summary>
    [Fact]
    public void A_compressed_sound_goes_into_a_build_whole_and_streams()
    {
        byte[] file = [.. "OggS"u8, 1, 2, 3];
        File.WriteAllBytes(Path.Combine(_project.Assets, "theme.ogg"), file);
        var assets = new ProjectAssets(_project.Assets);
        var scene = new Scene();
        var node = AssetDrop.CreateAudioSource(scene, "theme.ogg", Vector3.One);

        Assert.Equal(AssetDropKind.Audio, AssetDrop.Kind("Music/theme.ogg"));
        Assert.True(node.Components!.Audio!.Streams);
        var asset = Assert.Single(BuildDependencies.ForScene(scene, assets), asset => asset.Key == "theme.ogg");
        var cache = new CookCache(Path.Combine(_path, "cook"));
        var pack = Path.Combine(_path, "game.pack");
        AssetPack.Write(pack, new Dictionary<string, string> { [asset.Entry] = cache.Asset(asset, assets) }, default);
        using var opened = new AssetPack(pack);
        using var shipped = opened.Open(PackageEntries.RawEntry("theme.ogg"));
        using var copy = new MemoryStream();
        shipped.CopyTo(copy);
        Assert.Equal(file, copy.ToArray());
    }

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);
}
