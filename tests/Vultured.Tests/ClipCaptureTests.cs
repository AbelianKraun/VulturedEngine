using System.Numerics;

namespace Vultured.Tests;

/// <summary>The files behind <c>App.Captures</c>: encoding, the kept seconds, pictures in place of video, and sizes.</summary>
public sealed class ClipCaptureTests : IDisposable
{
    private const int Width = 320, Height = 180, Rate = 30;
    private readonly string _folder = Directory.CreateTempSubdirectory("vultured-clips-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>A frame of one colour that tells its number apart: red in the first second, green in the next and blue in the third.</summary>
    private static byte[] Frame(int number)
    {
        var rgba = new byte[Width * Height * 4];
        for (var at = 0; at < rgba.Length; at += 4) (rgba[at + number / Rate % 3], rgba[at + 3]) = (230, 255);
        return rgba;
    }

    private static float[] Tone(int frames)
    {
        var stereo = new float[frames * 2];
        for (var at = 0; at < frames; at++) stereo[at * 2] = stereo[at * 2 + 1] = 0.5f * MathF.Sin(at * MathF.Tau * 440 / 48000);
        return stereo;
    }

    private static void Record(IClipWriter writer, int frames)
    {
        for (var number = 0; number < frames; number++)
        {
            writer.Audio(Tone(48000 / Rate));
            writer.Video(Frame(number), number);
        }
    }

    [Theory]
    [InlineData(ClipFormat.Auto, null)]
    [InlineData(ClipFormat.Mp4, ".mp4")]
    [InlineData(ClipFormat.WebM, ".webm")]
    public void ARecordedClipPlaysBackItsPicturesAndItsSound(ClipFormat format, string? extension)
    {
        string path;
        long bytes;
        using (var writer = new ClipFileWriter(new() { Format = format, FrameRate = Rate }, Width, Height, _folder, "clip"))
        {
            Record(writer, 60);
            (path, bytes) = writer.Finish();
        }

        Assert.Equal(new FileInfo(path).Length, bytes);
        if (extension is not null) Assert.Equal(extension, Path.GetExtension(path));
        Assert.Equal([path], Directory.GetFiles(_folder));

        using var video = new VideoDecoder(path);
        Assert.InRange(video.Duration, 1.9, 2.2);
        var frames = 0;
        while (video.ReadVideo() is { } frame)
        {
            using (frame)
            {
                Assert.Equal((Width, Height), (frame.Width, frame.Height));
                // One frame of slack at the change of colour, and none of the middle of a second.
                if (frames % Rate == Rate / 2)
                {
                    var pixel = frame.Pixels.Slice((Height / 2 * Width + Width / 2) * 4, 3);
                    Assert.Equal(frames / Rate, pixel.IndexOf(Math.Max(pixel[0], Math.Max(pixel[1], pixel[2]))));
                    Assert.InRange(pixel[frames / Rate], 200, 255);
                }
            }
            frames++;
        }
        Assert.Equal(60, frames);

        using var audio = new VideoDecoder(path, audio: true);
        double heard = 0, square = 0;
        var samples = 0;
        while (audio.ReadAudio() is { } block)
        {
            heard += (double)block.Frames / VideoAudioFrame.SampleRate;
            foreach (var sample in block.Samples.AsSpan(0, block.Frames * 2)) square += Math.Pow(sample / 32768.0, 2);
            samples += block.Frames * 2;
        }
        Assert.InRange(heard, 1.9, 2.2);
        Assert.InRange(Math.Sqrt(square / samples), 0.25, 0.45);
    }

    [Fact]
    public void KeepingTheLastSecondsSavesThemAndGoesOn()
    {
        using var keeper = new ClipKeeper(new() { FrameRate = Rate }, Width, Height, seconds: 1);
        Assert.Throws<InvalidOperationException>(() => keeper.Save(_folder, "early"));

        for (var number = 0; number < 90; number++)
        {
            keeper.Audio(Tone(48000 / Rate));
            keeper.Video(Frame(number), number);
        }
        var saved = keeper.Save(_folder, "last");

        // It starts at a key frame, of which there is one every second.
        Assert.InRange(saved.Seconds, 0.9, 2.1);
        using (var video = new VideoDecoder(saved.Path))
        {
            VideoFrame? last = null;
            var frames = 0;
            while (video.ReadVideo() is { } frame)
            {
                last?.Dispose();
                last = frame;
                frames++;
            }
            Assert.Equal(saved.Frames, frames);
            Assert.True(last!.Pixels[(Height / 2 * Width + Width / 2) * 4 + 2] > 200, "The last frame is of the third second, which is blue.");
            last.Dispose();
        }

        keeper.Video(Frame(90), 90);
        Assert.NotEqual(saved.Path, keeper.Save(_folder, "last").Path);
    }

    [Fact]
    public void WithoutAnEncoderAClipBecomesPicturesAndASoundFile()
    {
        string folder;
        using (var writer = new ClipImageWriter(Width, Height, _folder, "clip", audio: true))
        {
            Record(writer, 5);
            (folder, var bytes) = writer.Finish();
            Assert.True(bytes > 0);
        }

        Assert.Equal(["audio.wav", "frame-00001.png", "frame-00002.png", "frame-00003.png", "frame-00004.png", "frame-00005.png"],
            Directory.GetFiles(folder).Select(Path.GetFileName).Order());
        var wave = File.ReadAllBytes(Path.Combine(folder, "audio.wav"));
        Assert.Equal(44 + 5 * 1600 * 4, wave.Length);
        Assert.Equal(wave.Length - 44, BitConverter.ToInt32(wave, 40));
    }

    [Fact]
    public void TheMixerGivesAClipWhatThePlayerHears()
    {
        using var audio = new AudioDevice(output: false);
        var tap = new AudioTap();
        audio.Renderer.AddTap(tap);
        using var sound = new SoundBuffer(audio, new PcmData([.. Tone(4800).Where((_, at) => at % 2 == 0).Select(value => (short)(value * 32767))], 1, 48000));
        using var source = new AudioSource(audio, sound);
        source.Play();

        var mixed = audio.Render(0.05);
        Assert.Equal(mixed, tap.Read());
        Assert.Contains(mixed, value => MathF.Abs(value) > 0.1f);
        Assert.Empty(tap.Read());

        audio.Renderer.RemoveTap(tap);
        audio.Render(0.05);
        Assert.Empty(tap.Read());
    }

    [Theory]
    [InlineData(null, null, 1f, 1920, 1080)]
    [InlineData(null, null, 2f, 3840, 2160)]
    [InlineData(1280, null, 1f, 1280, 720)]
    [InlineData(null, 2160, 1f, 3840, 2160)]
    [InlineData(1000, 1000, 1f, 1000, 1000)]
    public void APictureFollowsTheScreenUnlessToldOtherwise(int? width, int? height, float scale, int expectedWidth, int expectedHeight) =>
        Assert.Equal((expectedWidth, expectedHeight), new PictureSettings { Width = width, Height = height, Scale = scale }.Size(1920, 1080));

    [Theory]
    [InlineData(null, null, 2560, 1440, 1920, 1080)]
    [InlineData(null, null, 1001, 601, 1000, 600)]
    [InlineData(1281, null, 1920, 1080, 1280, 720)]
    public void AClipHasEvenSidesAndAtMost1080RowsByItself(int? width, int? height, int screenWidth, int screenHeight, int expectedWidth, int expectedHeight) =>
        Assert.Equal((expectedWidth, expectedHeight), new ClipSettings { Width = width, Height = height }.Size(screenWidth, screenHeight));

    [Fact]
    public void ALargePictureGivesUpSupersamplingBeforeSize()
    {
        Assert.Equal((3840, 2160, true), PictureLimits.Fit(3840, 2160, true, 16384, 7680L * 4320));
        Assert.Equal((3840, 2160, false), PictureLimits.Fit(3840, 2160, true, 16384, 20_000_000));
        var (width, height, supersampled) = PictureLimits.Fit(7680, 4320, false, 16384, 8_294_400);
        Assert.False(supersampled);
        Assert.InRange(width, 3838, 3840);
        Assert.InRange(height, 2158, 2160);
    }

    [Fact]
    public void AnotherShapeGetsBarsAndRoundingDoesNot()
    {
        Assert.Equal((0, 0, 1280, 720), PictureLimits.Fit(1920, 1080, 1280, 720));
        Assert.Equal((0, 0, 1366, 768), PictureLimits.Fit(1920, 1080, 1366, 768));
        Assert.Equal((280, 0, 720, 720), PictureLimits.Fit(1000, 1000, 1280, 720));
    }

    [Fact]
    public void WrongSettingsAreRefusedBeforeAnythingStarts()
    {
        var captures = new Captures(null);
        Refuse<ArgumentException>(() => captures.TakePicture(new() { Width = 5 }));
        Refuse<ArgumentException>(() => captures.TakePicture(new() { FileName = "../up" }));
        Refuse<ArgumentException>(() => captures.TakePicture(new() { Frame = new() { Width = 2 } }));
        Assert.Throws<ArgumentException>(() => captures.StartClip(new() { FrameRate = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => captures.KeepLast(1000));
        Refuse<InvalidOperationException>(() => captures.TakePicture());
        Refuse<InvalidOperationException>(() => captures.StopClip());
    }

    /// <summary>The call itself throws, before there is a task.</summary>
    private static void Refuse<T>(Func<Task<CaptureResult>> call) where T : Exception
    {
        Exception? refused = null;
        try { _ = call(); }
        catch (T error) { refused = error; }
        Assert.NotNull(refused);
    }

    [Fact]
    public void AFileNameThatIsTakenGetsANumber()
    {
        var first = CaptureFiles.Free(_folder, "shot", ".png");
        File.WriteAllText(first, "");
        Assert.Equal(Path.Combine(_folder, "shot (2).png"), CaptureFiles.Free(_folder, "shot", ".png"));
    }
}
