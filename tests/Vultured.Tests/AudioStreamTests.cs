using System.Buffers.Binary;

namespace Vultured.Tests;

/// <summary>Files decoded while they play, and the music player on top of them.</summary>
public sealed class AudioStreamTests : IDisposable
{
    private const int Rate = AudioRenderer.SampleRate;
    private readonly AudioDevice _device = new(output: false);
    private readonly string _folder = Directory.CreateTempSubdirectory("vultured-stream-tests").FullName;

    public void Dispose()
    {
        _device.Dispose();
        // A decoder thread may still be closing its file.
        for (var attempt = 0; attempt < 50; attempt++)
        {
            try { Directory.Delete(_folder, true); return; }
            catch (IOException) { Thread.Sleep(20); }
        }
    }

    /// <summary>A stereo WAV that holds each level for its number of seconds.</summary>
    private string Write(string name, params (float Level, float Seconds)[] parts) => Write(name, 2, parts);

    private string Write(string name, int channels, params (float Level, float Seconds)[] parts)
    {
        var samples = parts.SelectMany(part => Enumerable.Repeat((short)MathF.Round(part.Level * 32768), (int)(part.Seconds * Rate) * channels)).ToArray();
        var data = new byte[44 + samples.Length * 2];
        var header = new BinaryWriter(new MemoryStream(data));
        header.Write("RIFF"u8); header.Write(data.Length - 8); header.Write("WAVEfmt "u8); header.Write(16);
        header.Write((short)1); header.Write((short)channels); header.Write(Rate); header.Write(Rate * 2 * channels); header.Write((short)(2 * channels)); header.Write((short)16);
        header.Write("data"u8); header.Write(samples.Length * 2);
        for (var index = 0; index < samples.Length; index++) BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(44 + index * 2), samples[index]);
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    /// <summary>Plays faster than a sound card would and waits for the decoder: only blocks that carry sound count.</summary>
    private List<float> Hear(double seconds, Func<bool>? playing = null)
    {
        var heard = new List<float>();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (heard.Count < seconds * Rate && (playing?.Invoke() ?? true))
        {
            Assert.True(DateTime.UtcNow < deadline, "The stream gave no sound.");
            var block = _device.Render(256.0 / Rate);
            if (block.All(sample => sample == 0)) Thread.Sleep(1);
            else for (var index = 0; index < block.Length; index += 2) heard.Add(block[index]);
        }
        return heard;
    }

    private static int Changes(List<float> heard, float from, float to) =>
        Enumerable.Range(1, heard.Count - 1).Count(index => MathF.Abs(heard[index - 1] - from) < 0.01f && MathF.Abs(heard[index] - to) < 0.01f);

    [Fact]
    public void A_file_plays_to_its_end_while_it_is_decoded()
    {
        using var stream = new AudioStream(Write("line.wav", (0.25f, 1), (0.5f, 1)));
        using var source = new AudioSource(_device, stream) { Bus = AudioMixer.MusicBus };
        source.Play();
        var heard = Hear(10, () => source.IsPlaying);
        Assert.Equal(2, stream.Duration, 2);
        Assert.InRange(heard.Count, 2 * Rate - 256, 2 * Rate + 512);
        Assert.Equal(0.25f, heard[Rate / 2], 0.001f);
        Assert.Equal(0.5f, heard[Rate + Rate / 2], 0.001f);
        Assert.InRange(heard.FindIndex(sample => sample > 0.4f), Rate - 2, Rate + 2);
    }

    [Fact]
    public void A_loop_plays_the_intro_once_and_joins_to_the_sample()
    {
        using var stream = new AudioStream(Write("loop.wav", (0.1f, 0.5f), (0.3f, 0.5f), (0.4f, 0.25f), (0.8f, 1))) { LoopStart = 0.5, LoopEnd = 1.25 };
        using var source = new AudioSource(_device, stream) { Loop = true };
        source.Play();
        var heard = Hear(4);
        Assert.Equal(0, heard.Count(sample => sample > 0.5f)); // Never past the loop's end.
        Assert.Equal(1, Changes(heard, 0.1f, 0.3f));
        Assert.Equal(0, Changes(heard, 0.4f, 0.1f));
        Assert.InRange(Changes(heard, 0.4f, 0.3f), 4, 5);
        // From join to join the loop is as long as it was asked to be.
        var joins = Enumerable.Range(1, heard.Count - 1).Where(index => heard[index - 1] > 0.39f && heard[index] < 0.31f).ToArray();
        for (var index = 1; index < joins.Length; index++) Assert.InRange(joins[index] - joins[index - 1], 0.75 * Rate - 2, 0.75 * Rate + 2);
        Assert.InRange(stream.Position, 0.5, 1.25);
        source.Loop = false;
        Assert.Contains(Hear(3, () => source.IsPlaying), sample => sample > 0.7f);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_mono_file_is_as_loud_streamed_as_loaded(bool positioned, bool memory)
    {
        var path = Write("mono.wav", 1, (0.5f, 1));
        using var buffer = SoundBuffer.Load(_device, path);
        using var stream = memory ? new AudioStream(WavFile.Parse(File.ReadAllBytes(path))) : new AudioStream(path);
        System.Numerics.Vector3? place = positioned ? new(1, 0, 0) : null;
        using (var loaded = new AudioSource(_device, buffer) { Position = place })
        {
            loaded.Play();
            var stereo = _device.Render(0.1);
            Assert.Equal(positioned ? 0.5f : 0.5f * AudioListener.Center, stereo[^1], 0.002f);
        }
        using var streamed = new AudioSource(_device, stream) { Position = place };
        streamed.Play();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        float heard;
        while ((heard = _device.Render(0.01)[^1]) == 0 && DateTime.UtcNow < deadline) Thread.Sleep(1);
        Assert.Equal(positioned ? 0.5f : 0.5f * AudioListener.Center, heard, 0.002f);
    }

    [Fact]
    public void Samples_in_memory_loop_the_same_way()
    {
        var pcm = new PcmData([.. Enumerable.Repeat((short)3277, Rate), .. Enumerable.Repeat((short)9830, Rate)], 1, Rate);
        var track = _device.Music.Play(pcm, new() { LoopStart = 1, LoopEnd = 1.5 });
        var heard = Hear(3);
        Assert.Equal(1, Changes(heard, 0.1f * AudioListener.Center, 0.3f * AudioListener.Center));
        Assert.InRange(track.Position, 1, 1.5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_seek_behind_the_loop_turns_back_into_it(bool memory)
    {
        var path = Write("loop.wav", 1, (0.1f, 1), (0.3f, 1));
        using var stream = memory ? new AudioStream(WavFile.Parse(File.ReadAllBytes(path))) : new AudioStream(path);
        (stream.LoopStart, stream.LoopEnd) = (0.2, 0.6);
        using var source = new AudioSource(_device, stream) { Loop = true };
        source.Play();
        stream.Seek(1.5);

        var heard = 0f;
        for (var deadline = DateTime.UtcNow.AddSeconds(10); DateTime.UtcNow < deadline && heard < 0.05f; Thread.Sleep(1)) heard = _device.Render(0.05)[^1];

        Assert.Equal(0.1f * AudioListener.Center, heard, 0.002f);
        Assert.True(source.IsPlaying);
    }

    /// <summary>A pause menu whose exit opens a scene with music of its own.</summary>
    [Fact]
    public void Music_that_starts_while_the_old_one_is_paused_is_heard()
    {
        var music = _device.Music;
        music.Play(AudioMixerTests.Level(0.4f, 2));
        music.Pause();
        var menu = music.Play(AudioMixerTests.Level(0.6f, 2), new() { Crossfade = 1 });

        Assert.False(music.IsPaused);
        Assert.Same(menu, music.Current);
        Assert.Equal(0.6f, _device.Render(0.1)[^2], 0.002f);
    }

    [Fact]
    public void A_missing_or_broken_file_ends_with_an_error()
    {
        var path = Path.Combine(_folder, "broken.ogg");
        File.WriteAllText(path, "not a sound");
        using var stream = new AudioStream(path);
        using var source = new AudioSource(_device, stream);
        source.Play();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (source.IsPlaying && DateTime.UtcNow < deadline)
        {
            _device.Render(0.01);
            Thread.Sleep(1);
        }
        Assert.False(source.IsPlaying);
        Assert.NotNull(stream.Error);
    }

    [Fact]
    public void Music_crosses_from_one_track_to_the_next_at_constant_power()
    {
        var music = _device.Music;
        music.Open = key => key == "gone" ? throw new FileNotFoundException() : new AudioStream(AudioMixerTests.Level(key == "a" ? 0.4f : 0.6f, 2));
        var first = music.Play("a");
        Assert.Same(first, music.Play("a")); // A scene that asks for the music that plays changes nothing.
        Assert.Equal(0.4f, _device.Render(0.1)[^2], 0.002f);

        var second = music.Play("b", new() { Crossfade = 1 });
        for (var frame = 0; frame < 30; frame++) music.Update(1f / 60);
        var share = MathF.Sqrt(0.5f);
        Assert.Equal(share, first.Fade, 0.01f);
        Assert.Equal(share, second.Fade, 0.01f);
        Assert.Equal((0.4f + 0.6f) * share, _device.Render(0.1)[^2], 0.01f);
        for (var frame = 0; frame < 31; frame++) music.Update(1f / 60);
        Assert.False(first.IsPlaying);
        Assert.Same(second, music.Current);
        Assert.Equal(0.6f, _device.Render(0.1)[^2], 0.002f);

        Assert.Throws<FileNotFoundException>(() => music.Play("gone"));
        Assert.Same(second, music.Current);
        music.Pause();
        _device.Render(0.1);
        Assert.Equal(0, _device.Render(0.1)[^2]);
        music.Resume();
        Assert.Equal(0.6f, _device.Render(0.1)[^2], 0.002f);
        music.Stop(0);
        Assert.Null(music.Current);
        _device.Render(0.05);
        Assert.Equal(0, _device.Render(0.1)[^2]);
        Assert.Equal(0, _device.Renderer.Voices);
    }

    [Fact]
    public void Music_that_does_not_loop_ends_by_itself()
    {
        var track = _device.Music.Play(AudioMixerTests.Level(0.5f, 0.5f), new() { Loop = false, StartAt = 0.25 });
        _device.Render(0.2);
        _device.Music.Update(0.2f);
        Assert.Same(track, _device.Music.Current);
        _device.Render(0.1);
        _device.Music.Update(0.1f);
        Assert.Null(_device.Music.Current);
    }
}
