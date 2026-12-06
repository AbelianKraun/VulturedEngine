using FFmpeg.AutoGen;

namespace Vultured.Tests;

public sealed class VideoTests
{
    private static string Clip => Path.Combine(AppContext.BaseDirectory, "Assets", "video-signal.avi");

    [Fact]
    public void ConvertsTimestampsAndSeeksBackwardInStreamUnits()
    {
        var timeBase = new AVRational { num = 1, den = 90000 };
        Assert.Equal(0.5, VideoTiming.Seconds(45000, timeBase));
        Assert.Equal(135000, VideoTiming.SeekTimestamp(0.500009, 1, timeBase));
        Assert.Equal(-45000, VideoTiming.SeekTimestamp(0.5, -1, timeBase));
    }

    [Fact]
    public void UsesAudioClockAndSelectsLatestDueFrame()
    {
        Assert.Equal(1.5, VideoTiming.Advance(1, 0.25, 2, null));
        Assert.Equal(1.2, VideoTiming.Advance(1, 0.25, 2, 1.2));
        Assert.Equal(1, VideoTiming.Advance(1, 0.25, 2, 0.99));
        var timestamps = new[] { 1.0, 1.08, 1.16, 1.25 };
        Assert.Equal([1.0, 1.08, 1.16], timestamps.TakeWhile(pts => VideoTiming.IsDue(pts, 1.2)));
        Assert.False(VideoTiming.IsDue(1.25, 1.2));
    }

    [Theory]
    [InlineData(AVColorSpace.AVCOL_SPC_BT709, AVColorRange.AVCOL_RANGE_MPEG, 480, false, ffmpeg.SWS_CS_ITU709, false)]
    [InlineData(AVColorSpace.AVCOL_SPC_SMPTE170M, AVColorRange.AVCOL_RANGE_JPEG, 1080, false, ffmpeg.SWS_CS_ITU601, true)]
    [InlineData(AVColorSpace.AVCOL_SPC_UNSPECIFIED, AVColorRange.AVCOL_RANGE_UNSPECIFIED, 1080, false, ffmpeg.SWS_CS_ITU709, false)]
    [InlineData(AVColorSpace.AVCOL_SPC_UNSPECIFIED, AVColorRange.AVCOL_RANGE_UNSPECIFIED, 480, true, ffmpeg.SWS_CS_ITU601, true)]
    public void SelectsMatrixAndRange(AVColorSpace space, AVColorRange range, int height, bool fullFormat,
        int matrix, bool fullRange)
    {
        Assert.Equal(new VideoColor(matrix, fullRange), VideoColor.From(space, range, height, fullFormat));
    }

    [Fact]
    public void DecodesRgbaWithLimitedRangeBt601AndMonotonicPts()
    {
        using var decoder = new VideoDecoder(Clip);
        Assert.Equal(4, decoder.Duration, 3);
        for (int i = 0; i < 10; i++)
        {
            using var frame = Assert.IsType<VideoFrame>(decoder.ReadVideo());
            Assert.Equal(128, frame.Width);
            Assert.Equal(72, frame.Height);
            Assert.Equal(128 * 72 * 4, frame.ByteCount);
            Assert.Equal(i / 12d, frame.Pts, 5);

            // Fixture bar at (40, 66) is Y'=145, Cb=153, Cr=175 (BT.601 limited range).
            int pixel = (66 * frame.Width + 40) * 4;
            Assert.InRange(frame.Pixels[pixel], 222, 228);
            Assert.InRange(frame.Pixels[pixel + 1], 100, 106);
            Assert.InRange(frame.Pixels[pixel + 2], 197, 204);
            Assert.Equal(255, frame.Pixels[pixel + 3]);

            int black = (66 * frame.Width + 120) * 4;
            Assert.InRange(frame.Pixels[black], 0, 2);
            Assert.InRange(frame.Pixels[black + 1], 0, 2);
            Assert.InRange(frame.Pixels[black + 2], 0, 2);
        }

        decoder.Seek(2.23);
        using var sought = Assert.IsType<VideoFrame>(decoder.ReadVideo());
        Assert.InRange(sought.Pts, 2.23 - 1 / 12d, 2.23 + 1 / 12d);
        using var next = Assert.IsType<VideoFrame>(decoder.ReadVideo());
        Assert.True(next.Pts > sought.Pts);

        decoder.Seek(4);
        using var last = Assert.IsType<VideoFrame>(decoder.ReadVideo());
        Assert.Equal(47 / 12d, last.Pts, 5);
        Assert.Null(decoder.ReadVideo());
    }

    [Fact]
    public void ResamplesMonoToStereoAndTrimsAudioAtSeek()
    {
        using var decoder = new VideoDecoder(Clip, audio: true);
        var first = Assert.IsType<VideoAudioFrame>(decoder.ReadAudio());
        Assert.Equal(0, first.Pts, 5);
        Assert.InRange(first.Frames, 1, 4000);
        Assert.Contains(first.Samples.Take(first.Frames * 2), sample => sample != 0);
        for (int sample = 0; sample < first.Frames * 2; sample += 2)
            Assert.Equal(first.Samples[sample], first.Samples[sample + 1]);

        int total = first.Frames;
        while (decoder.ReadAudio() is { } frame) total += frame.Frames;
        Assert.Equal(4 * VideoAudioFrame.SampleRate, total);

        decoder.Seek(1.025);
        var sought = Assert.IsType<VideoAudioFrame>(decoder.ReadAudio());
        Assert.InRange(sought.Pts, 1.025 - 0.000001, 1.025 + 1.0 / VideoAudioFrame.SampleRate);
        Assert.True(sought.End > sought.Pts);
    }

    [Fact]
    public void BehaviourCreatesControlsAndRemovesPlayerThroughAppServices()
    {
        using var service = new VideoService();
        var scene = new Scene();
        var node = scene.Root.Add(new Node("screen"));
        var services = new AppServices(null!, scene, null!, null!, _ => null, _ => null, _ => null, _ => null,
            _ => null, _ => { }, _ => Clip, null!, service, _ => null);
        using var scripts = new ScriptSession(scene, null!, services, null);
        var script = scripts.Add(node, new VideoScript());
        var player = script.Player;

        Pump(service, () => player.PresentedTimestamp.HasValue, player);
        Assert.Equal(0, player.PresentedTimestamp!.Value, 5);
        Assert.True(SpinWait.SpinUntil(() => player.BufferedFrames == 4, TimeSpan.FromSeconds(10)));
        script.Play();
        service.Update(0);
        service.Update(0.01);
        Assert.Equal(1, player.PresentedFrames);
        service.Update(0.19);
        Assert.Equal(0.4, player.Position, 5);
        Assert.Equal(4 / 12d, player.PresentedTimestamp!.Value, 5);
        Assert.Equal(3, player.DroppedFrames);
        script.PauseAndSeek(1.54);
        Pump(service, () => player.PresentedTimestamp is > 1, player);
        Assert.InRange(player.PresentedTimestamp!.Value, 1.54 - 1 / 12d, 1.54 + 1 / 12d);
        Assert.Equal(1.54, player.Position, 5);
        Assert.False(player.IsPlaying);
        Assert.Equal(0.3f, player.Volume);

        int ends = 0;
        player.EndOfStream += _ => ends++;
        script.PauseAndSeek(3.9);
        Pump(service, () => player.PresentedTimestamp is > 3.8, player);
        script.Play();
        Pump(service, () => ends == 1, player, elapsed: 0.05);
        Assert.True(player.IsPlaying);
        Assert.Equal(0, player.Position);

        Assert.True(scripts.Remove(script));
        Assert.True(player.IsDisposed);
        Assert.False(service.HasPlayers);
    }

    [Fact]
    public void SerializedScenePreservesVideoComponent()
    {
        var scene = new Scene();
        var settings = new VideoSettings { File = "media/video.avi", Loop = true, Autoplay = false, Volume = 0.35f };
        scene.Root.Add(new Node("Screen") { Components = new NodeComponents { Video = settings } });
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(settings, Assert.Single(loaded.Root.Children).Components?.Video);
    }

    private static void Pump(VideoService service, Func<bool> ready, VideoPlayer player, double elapsed = 0)
    {
        Assert.True(SpinWait.SpinUntil(() =>
        {
            service.Update(elapsed);
            return ready() || player.Error is not null;
        }, TimeSpan.FromSeconds(10)), "Timed out waiting for the video worker.");
        Assert.Null(player.Error);
    }

    private sealed class VideoScript : Behaviour
    {
        public VideoPlayer Player { get; private set; } = null!;

        public override void Start()
        {
            Player = App.Videos.Open(App.AssetPath("video-signal.avi"));
            Player.Loop = true;
            Player.Volume = 0.3f;
        }

        public void Play()
        {
            Player.PlaybackRate = 2;
            Player.Play();
        }

        public void PauseAndSeek(double seconds)
        {
            Player.Pause();
            Player.Seek(seconds);
        }

        public override void Stop() => App.Videos.Remove(Player);
    }
}
