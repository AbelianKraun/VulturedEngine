using System.Numerics;

namespace Vultured.Tests;

/// <summary>The CPU halves of the browser player's audio and Canvas2D, shared with desktop.</summary>
public sealed class WebPlayerApiTests
{
    [Fact]
    public void AttenuationMatchesOpenAlInverseDistanceClamped()
    {
        Assert.Equal(1, AudioAttenuation.InverseClamped(0.5f, 2, 18, 1));
        Assert.Equal(1, AudioAttenuation.InverseClamped(2, 2, 18, 1));
        Assert.Equal(2f / (2 + 6), AudioAttenuation.InverseClamped(8, 2, 18, 1), 5);
        // Past the maximum distance the gain holds, which the Web Audio inverse model does not do on its own.
        Assert.Equal(AudioAttenuation.InverseClamped(18, 2, 18, 1), AudioAttenuation.InverseClamped(60, 2, 18, 1));
        Assert.Equal(1, AudioAttenuation.InverseClamped(40, 2, 18, 0));
    }

    [Fact]
    public void CanvasGeometryLaysOutTextLikeTheDesktopCanvas()
    {
        var font = File.ReadAllBytes(Path.Combine(RepositoryRoot(), "src", "Vultured.Editor", "Fonts", "Inter-Regular.ttf"));
        var canvas = new CanvasGeometry(font);
        canvas.BeginFrame(new Vector2(1600, 900), 2);
        Assert.Equal(new Vector2(800, 450), canvas.Size);

        const string note = "It is your handwriting, but you don't remember writing it.";
        var block = new TextBlock();
        TextLayout.Layout(block, canvas.Font, note, 22, 300);
        Assert.Equal(new Vector2(block.Width, block.Height), canvas.MeasureText(note, 22, 300));
        Assert.True(block.Lines.Count > 1, "A narrow box wraps the note.");

        canvas.DrawRect(Vector2.Zero, canvas.Size, new Vector4(0, 0, 0, 0.5f));
        canvas.PushClip(new Vector2(10, 10), new Vector2(100, 40));
        canvas.DrawText("E  read", new Vector2(20, 20), 19, Vector4.One);
        canvas.PopClip();
        Assert.Equal(2, canvas.Batches.Count);
        Assert.Equal(6, canvas.Batches[0].VertexCount);
        Assert.Equal(canvas.Vertices.Count, canvas.Batches.Sum(batch => batch.VertexCount));
        Assert.Equal((20, 20, 200, 80), canvas.Scissor(canvas.Batches[1], 1600, 900));
        Assert.Equal(0x80000000u, canvas.Vertices[0].Color);

        var version = canvas.AtlasVersion;
        canvas.BeginFrame(new Vector2(800, 450), 1);
        Assert.Empty(canvas.Vertices);
        Assert.Equal(version + 1, canvas.AtlasVersion);
    }

    [Fact]
    public void CanvasGeometryDrawsEachImageInItsOwnBatchAndTextOverTheAtlas()
    {
        var font = File.ReadAllBytes(Path.Combine(RepositoryRoot(), "src", "Vultured.Editor", "Fonts", "Inter-Regular.ttf"));
        var canvas = new CanvasGeometry(font);
        canvas.BeginFrame(new Vector2(800, 450), 1);
        using var icon = new DynamicTexture(2, 2);
        using var other = new DynamicTexture(2, 2);

        canvas.DrawRect(Vector2.Zero, new Vector2(10, 10), Vector4.One);
        canvas.DrawImage(icon, new Vector2(10, 20), new Vector2(30, 40), new Vector4(1, 0, 0, 1), new Vector4(0, 0, 0.5f, 1));
        canvas.DrawImage(icon, Vector2.Zero, Vector2.One);
        canvas.DrawImage(other, Vector2.Zero, Vector2.One);
        canvas.DrawText("A", Vector2.Zero, 16, Vector4.One);

        Assert.Equal([null, icon, other, null], canvas.Batches.Select(batch => (Texture?)batch.Image));
        Assert.Equal(12, canvas.Batches[1].VertexCount);
        var first = canvas.Vertices[canvas.Batches[1].FirstVertex];
        Assert.Equal(new Vector2(10, 20), first.Position);
        Assert.Equal(Vector2.Zero, first.Uv);
        Assert.Equal(new Vector2(0.5f, 1), canvas.Vertices[canvas.Batches[1].FirstVertex + 2].Uv);
        Assert.Equal(0xFF0000FFu, first.Color);
    }

    [Fact]
    public void CanvasGeometryDrawsTheBlurredBackgroundAtItsScreenPositionLikeTheDesktopCanvas()
    {
        var font = File.ReadAllBytes(Path.Combine(RepositoryRoot(), "src", "Vultured.Editor", "Fonts", "Inter-Regular.ttf"));
        var canvas = new CanvasGeometry(font);
        canvas.BeginFrame(new Vector2(1600, 900), 2);

        // A script's frosted panel: nothing for an empty rectangle or no opacity, then the backdrop, a tint and its title.
        canvas.DrawBlurredBackground(new Vector2(10, 10), Vector2.Zero);
        canvas.DrawBlurredBackground(new Vector2(10, 10), new Vector2(50, 50), 0);
        Assert.False(canvas.WantsBackdrop);
        canvas.PushClip(new Vector2(0, 0), new Vector2(500, 100));
        canvas.DrawBlurredBackground(new Vector2(400, 45), new Vector2(200, 90), 0.5f);
        canvas.PopClip();
        canvas.DrawRect(new Vector2(400, 45), new Vector2(200, 90), new Vector4(1, 1, 1, 0.1f));

        Assert.True(canvas.WantsBackdrop);
        Assert.Equal([true, false], canvas.Batches.Select(batch => batch.Backdrop));
        var backdrop = canvas.Batches[0];
        Assert.Equal(6, backdrop.VertexCount);
        Assert.Null(backdrop.Image);
        var first = canvas.Vertices[backdrop.FirstVertex];
        Assert.Equal(new Vector2(400, 45), first.Position);
        Assert.Equal(new Vector2(0.5f, 0.1f), first.Uv);
        Assert.Equal(new Vector2(0.75f, 0.3f), canvas.Vertices[backdrop.FirstVertex + 2].Uv);
        Assert.Equal(0x80FFFFFFu, first.Color);
        Assert.Equal((0, 0, 1000, 200), canvas.Scissor(backdrop, 1600, 900));

        canvas.BeginFrame(new Vector2(1600, 900), 2);
        Assert.False(canvas.WantsBackdrop);
    }

    [Fact]
    public void WebVideoClockSendsCommandsAndFollowsTheElementLikeTheDesktopPlayer()
    {
        var page = new FakeVideoPage();
        var clock = new WebVideoClock(page, "video/1", "clip.webm");
        var prepared = clock.PrepareAsync(CancellationToken.None);
        clock.Loop = true;
        clock.Volume = 3;
        clock.PlaybackRate = 0.1f;
        clock.Play();
        Assert.Equal((true, true, 1f, 0.25f), page.LastControl);

        // Metadata without a picture yet: nothing presented, no size, the duration known.
        Assert.False(clock.Apply([1, 0, 4, 0, 320, 180, 0, 0, 0, 0, 0]));
        Assert.Equal((0L, 0, 4.0), (clock.PresentedFrames, clock.Width, clock.Duration));
        Assert.False(prepared.IsCompleted);
        Assert.False(clock.Apply([4, 0.5, 4, 0, 320, 180, 0, 0, 2, 0.5, 0.5]));
        Assert.True(prepared.IsCompletedSuccessfully);
        Assert.Equal((0.5, 0.5, 1L, 2L, 320, 180), (clock.Position, clock.PresentedTimestamp!.Value, clock.PresentedFrames,
            clock.DroppedFrames, clock.Width, clock.Height));
        // The clock moves between pictures: the position follows it, the presented frame stays.
        Assert.False(clock.Apply([4, 0.52, 4, 0, 320, 180, 0, 0, 2, 0.5, 0.5]));
        Assert.Equal((0.52, 1L, 0.5), (clock.Position, clock.PresentedFrames, clock.PresentedTimestamp!.Value));

        // A seek is clamped to the duration and holds the position until the element has the new picture.
        clock.Seek(9);
        Assert.Equal((4.0, 4.0), (clock.Position, page.Seeked));
        Assert.False(clock.PrepareAsync(CancellationToken.None).IsCompleted);
        Assert.False(clock.Apply([4, 4, 4, 0, 320, 180, 0, 1, 2, 4, 4]));
        Assert.Equal(1, clock.PresentedFrames);

        // A looping element restarts itself: the end is reported once and playback goes on.
        Assert.True(clock.Apply([4, 0.1, 4, 1, 320, 180, 0, 0, 2, 0.1, 0.1]));
        Assert.True(clock.IsPlaying);
        Assert.False(clock.Apply([4, 0.2, 4, 1, 320, 180, 0, 0, 2, 0.2, 0.2]));
        clock.Loop = false;
        Assert.True(clock.Apply([4, 4, 4, 2, 320, 180, 0, 0, 2, 4, 4]));
        Assert.False(clock.IsPlaying);

        // A decoding error stops the player and Play is then ignored, as on desktop.
        clock.Apply([0, 0, 4, 2, 0, 0, 4, 0, 2, 0, 0]);
        Assert.Contains("format", clock.Error);
        clock.Play();
        Assert.False(clock.IsPlaying);
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Seek(double.NaN));
    }

    private sealed class FakeVideoPage : IWebVideo
    {
        public (bool Playing, bool Loop, float Volume, float Rate) LastControl { get; private set; }
        public double Seeked { get; private set; } = double.NaN;
        public void Add(string id, string file, byte[] bytes) { }
        public void Remove(string id) { }
        public void Control(string id, bool playing, bool loop, float volume, float rate) => LastControl = (playing, loop, volume, rate);
        public void Seek(string id, double seconds) => Seeked = seconds;
        public void Route(string id, string bus) { }
        public double[] Read(string ids) => [];
    }

    internal static string RepositoryRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Vultured.slnx"))) root = root.Parent;
        return root?.FullName ?? throw new DirectoryNotFoundException("Vultured.slnx was not found.");
    }
}
