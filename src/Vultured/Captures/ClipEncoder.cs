using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace Vultured;

/// <summary>A piece of encoded picture or sound, in ticks of its stream's encoder.</summary>
internal readonly record struct ClipPacket(byte[] Data, long Pts, long Dts, long Duration, bool Key, bool Audio);

/// <summary>
/// Turns RGBA frames and stereo sound into H.264, VP9 or MPEG-4 and AAC or Opus, with the first encoder of the FFmpeg
/// libraries that opens on this computer. One thread uses it.
/// </summary>
internal sealed unsafe class ClipEncoder : IDisposable
{
    private readonly record struct Choice(string Name, string Container, string Audio);

    private static readonly Choice[] H264 =
        [.. new[] { "h264_nvenc", "h264_amf", "h264_qsv", "h264_videotoolbox", "h264_mf", "libopenh264" }.Select(name => new Choice(name, "mp4", "aac"))];
    private static readonly Choice[] Vp9 = [new("libvpx-vp9", "webm", "libopus")];
    private static readonly Choice[] Mpeg4 = [new("mpeg4", "mp4", "aac")];

    private readonly Action<ClipPacket> _packets;
    private AVCodecContext* _video, _audio;
    private AVFrame* _picture, _sound;
    private AVPacket* _packet;
    private SwsContext* _convert;
    private readonly byte*[] _sourcePlanes = new byte*[4], _targetPlanes = new byte*[4];
    private readonly int[] _sourceStrides = new int[4], _targetStrides = new int[4];
    private int _filled;
    private long _samples;

    /// <summary>What encodes the picture, such as <c>h264_nvenc</c>.</summary>
    public string Name { get; private set; } = "";
    /// <summary><c>mp4</c> or <c>webm</c>, also the extension of the file.</summary>
    public string Container { get; private set; } = "";
    public int FrameRate { get; }
    public bool HasAudio => _audio != null;

    /// <param name="packets">Takes what comes out, on the calling thread.</param>
    /// <exception cref="NotSupportedException">No encoder for the format opens on this computer.</exception>
    public ClipEncoder(ClipFormat format, int width, int height, int frameRate, long bitsPerSecond, bool audio, Action<ClipPacket> packets)
    {
        _ = VideoDecoder.Native.Value;
        _packets = packets;
        FrameRate = frameRate;
        try
        {
            Choice[] choices = format switch
            {
                ClipFormat.Mp4 => [.. H264, .. Mpeg4],
                ClipFormat.WebM => Vp9,
                _ => [.. H264, .. Vp9, .. Mpeg4],
            };
            var audible = ffmpeg.av_log_get_level();
            // Trying an encoder this computer lacks is no error.
            ffmpeg.av_log_set_level(ffmpeg.AV_LOG_QUIET);
            try
            {
                foreach (var choice in choices)
                {
                    if (!OpenVideo(choice.Name, width, height, bitsPerSecond)) continue;
                    (Name, Container) = (choice.Name, choice.Container);
                    if (audio && !OpenAudio(choice.Audio)) Log.Warning($"The clip has no sound: FFmpeg cannot open its encoder {choice.Audio}.");
                    break;
                }
            }
            finally { ffmpeg.av_log_set_level(audible); }
            if (_video == null)
                throw new NotSupportedException($"No video encoder opens for {(format == ClipFormat.Auto ? "clips" : format)} of {width}x{height}. Tried {string.Join(", ", choices.Select(choice => choice.Name))}.");
            _packet = ffmpeg.av_packet_alloc();
            if (_packet == null) throw new OutOfMemoryException();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private bool OpenVideo(string name, int width, int height, long bits)
    {
        var codec = ffmpeg.avcodec_find_encoder_by_name(name);
        if (codec == null) return false;
        var context = ffmpeg.avcodec_alloc_context3(codec);
        if (context == null) throw new OutOfMemoryException();
        AVDictionary* options = null;
        try
        {
            var planar = name is "libopenh264" or "libvpx-vp9" or "mpeg4";
            (context->width, context->height) = (width, height);
            context->pix_fmt = planar ? AVPixelFormat.AV_PIX_FMT_YUV420P : AVPixelFormat.AV_PIX_FMT_NV12;
            context->time_base = new AVRational { num = 1, den = FrameRate };
            context->framerate = new AVRational { num = FrameRate, den = 1 };
            context->sample_aspect_ratio = new AVRational { num = 1, den = 1 };
            context->bit_rate = bits;
            context->rc_max_rate = bits * 3 / 2;
            context->rc_buffer_size = (int)Math.Min(int.MaxValue, bits * 2);
            // The last seconds start at a key frame, so there is one every second. Without B-frames packets leave in order.
            context->gop_size = FrameRate;
            context->max_b_frames = 0;
            context->color_range = AVColorRange.AVCOL_RANGE_MPEG;
            context->colorspace = AVColorSpace.AVCOL_SPC_BT709;
            context->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
            context->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
            context->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
            if (planar) context->thread_count = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
            foreach (var (key, value) in Tuning(name)) ffmpeg.av_dict_set(&options, key, value, 0);
            if (ffmpeg.avcodec_open2(context, codec, &options) < 0) return false;

            _picture = ffmpeg.av_frame_alloc();
            if (_picture == null) throw new OutOfMemoryException();
            _picture->format = (int)context->pix_fmt;
            (_picture->width, _picture->height) = (width, height);
            (_picture->color_range, _picture->colorspace) = (context->color_range, context->colorspace);
            (_picture->color_primaries, _picture->color_trc) = (context->color_primaries, context->color_trc);
            VideoDecoder.Check(ffmpeg.av_frame_get_buffer(_picture, 0), "allocate the clip's picture");
            _convert = ffmpeg.sws_getContext(width, height, AVPixelFormat.AV_PIX_FMT_RGBA, width, height, context->pix_fmt,
                (int)SwsFlags.SWS_BILINEAR, null, null, null);
            if (_convert == null) throw new InvalidOperationException("FFmpeg could not create the clip's converter.");
            var bt709 = *(int_array4*)ffmpeg.sws_getCoefficients(ffmpeg.SWS_CS_ITU709);
            VideoDecoder.Check(ffmpeg.sws_setColorspaceDetails(_convert, in bt709, 1, in bt709, 0, 0, 1 << 16, 1 << 16), "set the clip's color matrix");
            _video = context;
            context = null;
            return true;
        }
        finally
        {
            ffmpeg.av_dict_free(&options);
            ffmpeg.avcodec_free_context(&context);
        }
    }

    /// <summary>Settings for a recording beside a game: little latency and work, good quality at the bit rate.</summary>
    private static (string, string)[] Tuning(string name) => name switch
    {
        "h264_nvenc" => [("preset", "p4"), ("tune", "hq"), ("rc", "vbr"), ("profile", "high")],
        "h264_amf" => [("usage", "transcoding"), ("quality", "balanced"), ("rc", "vbr_peak"), ("profile", "high")],
        "h264_qsv" => [("preset", "faster"), ("profile", "high")],
        "h264_mf" => [("rate_control", "u_vbr"), ("scenario", "display_remoting")],
        "libopenh264" => [("rc_mode", "bitrate"), ("allow_skip_frames", "0")],
        "libvpx-vp9" => [("deadline", "realtime"), ("cpu-used", "8"), ("row-mt", "1"), ("lag-in-frames", "0")],
        _ => [],
    };

    private bool OpenAudio(string name)
    {
        var codec = ffmpeg.avcodec_find_encoder_by_name(name);
        if (codec == null) return false;
        var context = ffmpeg.avcodec_alloc_context3(codec);
        if (context == null) throw new OutOfMemoryException();
        try
        {
            context->sample_fmt = name == "aac" ? AVSampleFormat.AV_SAMPLE_FMT_FLTP : AVSampleFormat.AV_SAMPLE_FMT_FLT;
            context->sample_rate = AudioRenderer.SampleRate;
            context->time_base = new AVRational { num = 1, den = AudioRenderer.SampleRate };
            context->bit_rate = 192_000;
            context->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
            ffmpeg.av_channel_layout_default(&context->ch_layout, 2);
            if (ffmpeg.avcodec_open2(context, codec, null) < 0) return false;
            _sound = ffmpeg.av_frame_alloc();
            if (_sound == null) throw new OutOfMemoryException();
            _sound->format = (int)context->sample_fmt;
            _sound->sample_rate = context->sample_rate;
            _sound->nb_samples = context->frame_size;
            VideoDecoder.Check(ffmpeg.av_channel_layout_copy(&_sound->ch_layout, &context->ch_layout), "copy the clip's audio layout");
            VideoDecoder.Check(ffmpeg.av_frame_get_buffer(_sound, 0), "allocate the clip's sound");
            _audio = context;
            context = null;
            return true;
        }
        finally { ffmpeg.avcodec_free_context(&context); }
    }

    /// <summary>Encodes a picture.</summary>
    /// <param name="rgba">Tightly packed rows, the top one first.</param>
    /// <param name="index">When it shows, in frames of the frame rate from the start. It must grow from call to call.</param>
    public void Video(ReadOnlySpan<byte> rgba, long index)
    {
        if (rgba.Length != _video->width * _video->height * 4) throw new ArgumentException("The picture has another size than the clip.", nameof(rgba));
        VideoDecoder.Check(ffmpeg.av_frame_make_writable(_picture), "reuse the clip's picture");
        _sourceStrides[0] = _video->width * 4;
        for (uint plane = 0; plane < 4; plane++)
        {
            _targetPlanes[plane] = _picture->data[plane];
            _targetStrides[plane] = _picture->linesize[plane];
        }
        fixed (byte* source = rgba)
        {
            _sourcePlanes[0] = source;
            VideoDecoder.Check(ffmpeg.sws_scale(_convert, _sourcePlanes, _sourceStrides, 0, _video->height, _targetPlanes, _targetStrides), "convert the clip's picture");
        }
        _picture->pts = index;
        _picture->duration = 1;
        Encode(_video, _picture, audio: false);
    }

    /// <summary>Encodes interleaved stereo samples, which follow the ones before.</summary>
    public void Audio(ReadOnlySpan<float> stereo)
    {
        if (_audio == null) return;
        while (stereo.Length > 0)
        {
            if (_filled == 0) VideoDecoder.Check(ffmpeg.av_frame_make_writable(_sound), "reuse the clip's sound");
            var frames = Math.Min(stereo.Length / 2, _audio->frame_size - _filled);
            if (_audio->sample_fmt == AVSampleFormat.AV_SAMPLE_FMT_FLTP)
            {
                var left = (float*)_sound->data[0];
                var right = (float*)_sound->data[1];
                for (var index = 0; index < frames; index++)
                    (left[_filled + index], right[_filled + index]) = (stereo[index * 2], stereo[index * 2 + 1]);
            }
            else stereo[..(frames * 2)].CopyTo(new Span<float>((float*)_sound->data[0] + _filled * 2, frames * 2));
            _filled += frames;
            stereo = stereo[(frames * 2)..];
            if (_filled == _audio->frame_size) SendSound();
        }
    }

    /// <summary>Leaves out up to <paramref name="samples"/> of the sound to come, in whole blocks. Returns how many it left out.</summary>
    public long SkipSound(long samples)
    {
        if (_audio == null) return samples;
        samples -= samples % _audio->frame_size;
        _samples += samples;
        return samples;
    }

    private void SendSound()
    {
        _sound->pts = _samples;
        _samples += _audio->frame_size;
        _filled = 0;
        Encode(_audio, _sound, audio: true);
    }

    /// <summary>Gives out everything the encoders still hold.</summary>
    public void Finish()
    {
        if (_audio != null)
        {
            // The last sound fills up with silence.
            if (_filled > 0) Audio(new float[(_audio->frame_size - _filled) * 2]);
            Encode(_audio, null, audio: true);
        }
        Encode(_video, null, audio: false);
    }

    private void Encode(AVCodecContext* codec, AVFrame* frame, bool audio)
    {
        VideoDecoder.Check(ffmpeg.avcodec_send_frame(codec, frame), "encode the clip");
        while (true)
        {
            var result = ffmpeg.avcodec_receive_packet(codec, _packet);
            if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) || result == ffmpeg.AVERROR_EOF) return;
            VideoDecoder.Check(result, "encode the clip");
            var data = new ReadOnlySpan<byte>(_packet->data, _packet->size).ToArray();
            _packets(new(data, _packet->pts, _packet->dts, audio ? codec->frame_size : 1, (_packet->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0, audio));
            ffmpeg.av_packet_unref(_packet);
        }
    }

    /// <summary>Seconds of a packet's time from the start.</summary>
    public double Seconds(in ClipPacket packet) => packet.Audio ? (double)packet.Pts / AudioRenderer.SampleRate : (double)packet.Pts / FrameRate;

    /// <summary>Starts a file with these encoders' streams.</summary>
    public ClipFile Create(string path) => new(path, Container, _video, _audio);

    public void Dispose()
    {
        var videoCodec = _video;
        var audioCodec = _audio;
        var picture = _picture;
        var sound = _sound;
        var packet = _packet;
        ffmpeg.avcodec_free_context(&videoCodec);
        ffmpeg.avcodec_free_context(&audioCodec);
        ffmpeg.av_frame_free(&picture);
        ffmpeg.av_frame_free(&sound);
        ffmpeg.av_packet_free(&packet);
        ffmpeg.sws_freeContext(_convert);
        _video = _audio = null;
        _picture = _sound = null;
        _packet = null;
        _convert = null;
    }
}

/// <summary>An MP4 or WebM file being written.</summary>
internal sealed unsafe class ClipFile : IDisposable
{
    private readonly string _path;
    private readonly string _unfinished;
    private AVFormatContext* _format;
    private AVPacket* _packet;
    private readonly AVRational _videoBase, _audioBase;
    private bool _finished;

    internal ClipFile(string path, string container, AVCodecContext* video, AVCodecContext* audio)
    {
        // A file cut short never carries the final name.
        (_path, _unfinished) = (path, path + CaptureFiles.Unfinished);
        try
        {
            AVFormatContext* format = null;
            VideoDecoder.Check(ffmpeg.avformat_alloc_output_context2(&format, null, container, "file:" + _unfinished), "start the clip's file");
            _format = format;
            _packet = ffmpeg.av_packet_alloc();
            if (_packet == null) throw new OutOfMemoryException();
            Add(video);
            _videoBase = video->time_base;
            if (audio != null)
            {
                Add(audio);
                _audioBase = audio->time_base;
            }
            VideoDecoder.Check(ffmpeg.avio_open(&format->pb, "file:" + _unfinished, ffmpeg.AVIO_FLAG_WRITE), $"create {_unfinished}");
            AVDictionary* options = null;
            // The index at the front lets a web page play the file while it loads.
            if (container == "mp4") ffmpeg.av_dict_set(&options, "movflags", "+faststart", 0);
            var result = ffmpeg.avformat_write_header(format, &options);
            ffmpeg.av_dict_free(&options);
            VideoDecoder.Check(result, "write the clip's header");
        }
        catch
        {
            Dispose();
            throw;
        }

        void Add(AVCodecContext* codec)
        {
            var stream = ffmpeg.avformat_new_stream(_format, null);
            if (stream == null) throw new OutOfMemoryException();
            VideoDecoder.Check(ffmpeg.avcodec_parameters_from_context(stream->codecpar, codec), "describe the clip's stream");
            stream->codecpar->codec_tag = 0;
            stream->time_base = codec->time_base;
            if (codec->framerate.num > 0) stream->avg_frame_rate = codec->framerate;
        }
    }

    /// <param name="offset">Seconds to take off its time.</param>
    public void Write(in ClipPacket packet, double offset = 0)
    {
        var index = packet.Audio ? 1 : 0;
        var from = packet.Audio ? _audioBase : _videoBase;
        var stream = _format->streams[index];
        var shift = (long)Math.Round(offset * from.den / from.num);
        VideoDecoder.Check(ffmpeg.av_new_packet(_packet, packet.Data.Length), "write the clip");
        packet.Data.CopyTo(new Span<byte>(_packet->data, packet.Data.Length));
        _packet->stream_index = index;
        _packet->pts = packet.Pts - shift;
        _packet->dts = packet.Dts - shift;
        _packet->duration = packet.Duration;
        if (packet.Key) _packet->flags |= ffmpeg.AV_PKT_FLAG_KEY;
        ffmpeg.av_packet_rescale_ts(_packet, from, stream->time_base);
        VideoDecoder.Check(ffmpeg.av_interleaved_write_frame(_format, _packet), "write the clip");
    }

    /// <summary>Completes the file under its name and returns its length in bytes.</summary>
    public long Finish()
    {
        VideoDecoder.Check(ffmpeg.av_write_trailer(_format), "finish the clip");
        Release();
        File.Move(_unfinished, _path);
        _finished = true;
        return new FileInfo(_path).Length;
    }

    private void Release()
    {
        var packet = _packet;
        ffmpeg.av_packet_free(&packet);
        _packet = null;
        if (_format == null) return;
        ffmpeg.avio_closep(&_format->pb);
        ffmpeg.avformat_free_context(_format);
        _format = null;
    }

    public void Dispose()
    {
        Release();
        if (!_finished) File.Delete(_unfinished);
    }
}
