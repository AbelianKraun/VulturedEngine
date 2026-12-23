using System.Numerics;
using System.Text.Json;
using StbImageSharp;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Sprite clips played by behaviours in a running scene, and the ones an Aseprite export or a grid brings.</summary>
public sealed class SpriteAnimatorTests : IDisposable
{
    private readonly ForceStage _stage = new();
    private readonly DynamicTexture _sheet = new(64, 16) { Sprites = SpriteSheet.Grid(64, 16, 16, 16, "hero/") };

    public void Dispose()
    {
        _stage.Dispose();
        _sheet.Dispose();
    }

    private static readonly SpriteAnimatorSettings Hero = new()
    {
        Clips =
        [
            new() { Name = "Idle", Frames = [new() { Region = "hero/0", Duration = 0.5f }, new() { Region = "hero/1", Duration = 0.1f }] },
            SpriteClip.FromStrip("Walk", "hero/", 1, 3, framesPerSecond: 10, SpriteLoop.PingPong) with { },
            new() { Name = "Hit", Loop = SpriteLoop.Once, Frames = [new() { Region = "hero/3", Event = "swing" }, new() { Region = "hero/2", Event = "land" }] },
        ],
    };

    private sealed class Player : Behaviour
    {
        public readonly List<string> Heard = [];
        public SpriteAnimator Animator => App.GetSpriteAnimator(Node)!;
        public override void OnAnimationEvent(AnimationEvent marker) => Heard.Add(FormattableString.Invariant($"{marker.Clip}:{marker.Name}@{marker.Time:0.0}"));
    }

    private Player Add(SpriteAnimatorSettings settings)
    {
        var node = _stage.Add("Hero", new() { Sprite = new() { PixelsPerUnit = 16 }, SpriteAnimator = settings });
        _stage.App.GetSprite(node)!.Texture = _sheet;
        return _stage.App.AddBehaviour<Player>(node);
    }

    private string? Shown(Player player) => _stage.App.GetSprite(player.Node)!.Region;

    [Fact]
    public void A_script_switches_clips_turns_the_hero_and_hears_its_frames()
    {
        var player = Add(Hero);
        _stage.Run(0.4f);
        Assert.Equal(("Idle", "hero/0"), (player.Animator.Clip, Shown(player)));
        _stage.Run(0.15f);
        Assert.Equal("hero/1", Shown(player));

        // At once, not at the next frame.
        player.Animator.Play("Walk");
        Assert.Equal("hero/1", Shown(player));
        player.Animator.FlipX = true;
        Assert.True(_stage.App.GetSprite(player.Node)!.Settings.FlipX);
        var seen = new List<string?>();
        _stage.Run(0.8f, () =>
        {
            player.Animator.Play("Walk"); // Held every frame: it goes on.
            if (seen.LastOrDefault() != Shown(player)) seen.Add(Shown(player));
        });
        Assert.Equal(["hero/1", "hero/2", "hero/3", "hero/2", "hero/1", "hero/2", "hero/3", "hero/2"], seen.Take(8));

        player.Animator.Play("Hit");
        _stage.Run(0.5f);
        Assert.Equal(["Hit:swing@0.0", "Hit:land@0.1"], player.Heard);
        Assert.Equal((true, false, "hero/2"), (player.Animator.Finished, player.Animator.Playing, Shown(player)));
        player.Animator.Play("Hit");
        _stage.Run(0.05f);
        Assert.Equal((false, "hero/3", 3), (player.Animator.Finished, Shown(player), player.Heard.Count));
    }

    [Fact]
    public void Speed_stop_resume_frame_and_a_new_clip_in_the_settings_take_effect()
    {
        var player = Add(Hero with { Clip = "Walk", Speed = 0 });
        _stage.Run(1);
        Assert.Equal(0, player.Animator.Frame);
        player.Animator.Speed = 2;
        _stage.Run(0.07f);
        Assert.Equal(1, player.Animator.Frame);
        player.Animator.Stop();
        _stage.Run(1);
        Assert.Equal(1, player.Animator.Frame);
        player.Animator.Frame = 2;
        Assert.Equal("hero/3", Shown(player));
        player.Animator.Resume();
        _stage.Run(0.07f);
        Assert.Equal(1, player.Animator.Frame);

        player.Animator.Settings = player.Animator.Settings with { Clip = "Idle" };
        _stage.Run(ForceStage.Frame);
        Assert.Equal("Idle", player.Animator.Clip);
        player.Node.Components = player.Node.Components! with { SpriteAnimator = null };
        Assert.Null(_stage.App.GetSpriteAnimator(player.Node));
        _stage.Run(0.1f);
    }

    [Fact]
    public void An_animator_that_does_not_play_on_start_waits_and_an_unknown_clip_warns_once()
    {
        var player = Add(Hero with { Play = false });
        _stage.Run(1);
        Assert.Null(player.Animator.Clip);
        var warnings = 0;
        void Listen(LogLevel level, string message, LogContext context) => warnings += context.Node == player.Node && message.Contains("'Fly'") ? 1 : 0;
        Log.Traced += Listen;
        try
        {
            player.Animator.Play("Fly");
            _stage.Run(0.2f);
        }
        finally { Log.Traced -= Listen; }
        Assert.Equal(1, warnings);
    }

    [Fact]
    public void A_clip_that_does_not_exist_leaves_the_one_that_plays()
    {
        var player = Add(Hero with { Clip = "Walk" });
        _stage.Run(0.05f);
        player.Animator.Play("Wlak");
        Assert.Equal(("Walk", true, false), (player.Animator.Clip, player.Animator.Playing, player.Animator.Finished));
        _stage.Run(0.1f);
        Assert.Equal(1, player.Animator.Frame);
    }

    [Fact]
    public void A_note_and_a_repeated_tag_in_aseprite_do_not_stop_the_import()
    {
        var sheet = AsepriteSheet.Parse(Aseprite.Replace("\"step\"", "\"two\\nlines\"").Replace("\"Back\"", "\"Walk\""));

        Assert.Equal(["Walk", "Walk 2", "Jump"], sheet.Clips.Select(clip => clip.Name));
        Assert.All(sheet.Clips.SelectMany(clip => clip.Frames), frame => Assert.Null(frame.Event));
    }

    [Fact]
    public void A_long_step_ends_a_clip_and_skips_whole_turns_of_a_loop()
    {
        var node = new Node("Hero") { Components = new() { Sprite = new(), SpriteAnimator = Hero with { Clip = "Hit" } } };
        var animator = node.Runtime.SpriteAnimator!;
        animator.Advance(1000);
        Assert.True(animator.Finished);
        Assert.Equal(["swing", "land"], animator.RaisedEvents.Select(marker => marker.Name));
        animator.Play("Idle");
        animator.Advance(6000.3f);
        Assert.True(animator.Playing);
    }

    private const string Aseprite = """
        { "frames": {
            "hero 0.aseprite": { "frame": {"x":0,"y":0,"w":16,"h":16}, "rotated": false, "trimmed": false, "spriteSourceSize": {"x":0,"y":0,"w":16,"h":16}, "sourceSize": {"w":16,"h":16}, "duration": 200 },
            "hero 1.aseprite": { "frame": {"x":16,"y":0,"w":8,"h":12}, "rotated": false, "trimmed": true, "spriteSourceSize": {"x":4,"y":2,"w":8,"h":12}, "sourceSize": {"w":16,"h":16}, "duration": 50 },
            "hero 2.aseprite": { "frame": {"x":32,"y":0,"w":16,"h":16}, "rotated": false, "trimmed": false, "spriteSourceSize": {"x":0,"y":0,"w":16,"h":16}, "sourceSize": {"w":16,"h":16}, "duration": 100 } },
          "meta": { "app": "https://www.aseprite.org/", "size": {"w":64,"h":16}, "scale": "1",
            "frameTags": [ { "name": "Walk", "from": 0, "to": 2, "direction": "pingpong" }, { "name": "Back", "from": 1, "to": 2, "direction": "reverse" },
              { "name": "Jump", "from": 0, "to": 1, "direction": "forward", "repeat": "2" } ],
            "layers": [ { "name": "Body", "cels": [ { "frame": 1, "data": "step" } ] } ] } }
        """;

    [Fact]
    public void An_aseprite_sheet_gives_regions_that_stay_aligned_and_a_clip_for_each_tag()
    {
        var sheet = AsepriteSheet.Parse(Aseprite, new(0.5f, 0));
        Assert.Equal(["hero 0", "hero 1", "hero 2"], sheet.Regions.Select(region => region.Name));
        // The canvas's bottom centre is 2 pixels below the trimmed frame, which starts 4 pixels in.
        Assert.Equal(new Vector2(0.5f, -2f / 12), sheet.Find("hero 1")!.Pivot);
        Assert.Equal([("Walk", SpriteLoop.PingPong), ("Back", SpriteLoop.Loop), ("Jump", SpriteLoop.Once)], sheet.Clips.Select(clip => (clip.Name, clip.Loop)));
        Assert.Equal([new("hero 0", 0.2f, null), new("hero 1", 0.05f, "step"), new("hero 2", 0.1f, null)],
            sheet.Clips[0].Frames.Select(frame => (frame.Region, frame.Duration, frame.Event)));
        Assert.Equal(["hero 2", "hero 1"], sheet.Clips[1].Frames.Select(frame => frame.Region));
        Assert.Equal(["hero 0", "hero 1", "hero 0", "hero 1"], sheet.Clips[2].Frames.Select(frame => frame.Region));

        var read = SpriteSheet.Read(sheet.Write());
        Assert.Equal(JsonSerializer.Serialize(sheet.Clips), JsonSerializer.Serialize(read.Clips));
        Assert.Equal(sheet.Regions, read.Regions);

        Assert.Equal("Default", Assert.Single(AsepriteSheet.Parse(Aseprite.Replace("frameTags", "otherTags")).Clips).Name);
        Assert.Throws<InvalidDataException>(() => AsepriteSheet.Parse("{}"));
        Assert.Throws<InvalidDataException>(() => AsepriteSheet.Parse(Aseprite.Replace("\"rotated\": false", "\"rotated\": true")));
        Assert.Throws<InvalidDataException>(() => AsepriteSheet.Parse(Aseprite.Replace("\"to\": 2", "\"to\": 9")));
    }

    [Fact]
    public void An_image_imports_its_aseprite_sheet_again_when_it_changes_and_an_animator_plays_its_tags()
    {
        var project = Directory.CreateTempSubdirectory("vultured-aseprite-");
        try
        {
            var assets = new ProjectAssets(project.CreateSubdirectory("Assets").FullName);
            Directory.CreateDirectory(Path.Combine(assets.TextureFile("Art")));
            PngEncoder.Save(assets.TextureFile("Art/hero.png"), 64, 16, Enumerable.Repeat((byte)255, 64 * 16 * 4).ToArray());
            File.WriteAllText(assets.TextureFile("Art/hero.json"), Aseprite);
            assets.SetImportSettings("Art/hero.png", assets.ImportSettings("Art/hero.png") with { Lossless = true, Sprites = new() { Aseprite = "hero.json", Pivot = new(0.5f, 0), Extrude = 1 } });
            var sheet = assets.ReadSprites("Art/hero.png")!;
            Assert.Equal(["Walk", "Back", "Jump"], sheet.Clips.Select(clip => clip.Name));
            Assert.Equal(new Vector2(0.5f, -2f / 12), sheet.Find("hero 1")!.Pivot);

            File.WriteAllText(assets.TextureFile("Art/hero.json"), Aseprite.Replace("\"Walk\"", "\"Run\""));
            sheet = assets.ReadSprites("Art/hero.png")!;
            Assert.Equal("Run", sheet.Clips[0].Name);

            assets.NewFolder("", "Moved");
            assets.MoveAsset("Art/hero.png", "Moved/hero.png");
            Assert.Equal("Run", assets.ReadSprites("Moved/hero.png")!.Clips[0].Name);

            using var texture = new DynamicTexture(sheet.Width, sheet.Height) { Sprites = sheet };
            var node = _stage.Add("Hero", new() { Sprite = new(), SpriteAnimator = new() });
            _stage.App.GetSprite(node)!.Texture = texture;
            _stage.Run(0.22f);
            Assert.Equal("hero 1", _stage.App.GetSprite(node)!.Region);
            _stage.App.GetSpriteAnimator(node)!.Play("Back");
            Assert.Equal("hero 2", _stage.App.GetSprite(node)!.Region);
        }
        finally { project.Delete(recursive: true); }
    }

    [Fact]
    public void The_scene_file_keeps_the_clips_and_bad_ones_are_refused()
    {
        var scene = new Scene();
        scene.Root.Add(new Node("Hero") { Components = new() { Sprite = new() { Parallax = new(0.5f, 1) }, SpriteAnimator = Hero } });
        var copy = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        var components = Assert.Single(copy.Root.Children).Components!;
        Assert.Equal(new Vector2(0.5f, 1), components.Sprite!.Parallax);
        Assert.Equal(JsonSerializer.Serialize(Hero), JsonSerializer.Serialize(components.SpriteAnimator));

        Hero.Validate();
        Assert.Throws<ArgumentException>(() => (Hero with { Speed = -1 }).Validate());
        Assert.Throws<ArgumentException>(() => (Hero with { Clips = [Hero.Clips[0], Hero.Clips[0]] }).Validate());
        Assert.Throws<ArgumentException>(() => (Hero with { Clips = [new() { Name = "Bad", Frames = [new() { Region = "hero/0", Duration = 0 }] }] }).Validate());
    }
}
