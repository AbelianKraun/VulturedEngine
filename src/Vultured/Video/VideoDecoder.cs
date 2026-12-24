using System.Buffers;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace Vultured;

internal sealed class VideoFrame(double pts, double duration, int width, int height) : IDisposable
{
    private byte[]? _pixels = ArrayPool<byte>.Shared.Rent(checked(width * height * 4 + 64));

    internal double Pts { get; } = pts;
    internal double Duration { get; } = duration;
    internal int Width { get; } = width;
    internal int Height { get; } = height;
    internal int ByteCount => Width * Height * 4;
    internal Span<byte> Pixels => (_pixels ?? throw new ObjectDisposedException(nameof(VideoFrame))).AsSpan(0, ByteCount);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _pixels, null) is { } pixels) ArrayPool<byte>.Shared.Return(pixels);
    }
}

internal sealed record VideoAudioFrame(double Pts, short[] Samples, int Frames)
{
    internal const int SampleRate = 48000;
    internal double End => Pts + (double)Frames / SampleRate;
}

/// <summary>One selected stream and its decoder. Used exclusively by its decoding worker.</summary>
internal sealed unsafe class VideoDecoder : IDisposable
{
    /// <summary>Loads the FFmpeg libraries the first time, for the decoder and for <see cref="ClipEncoder"/>.</summary>
    internal static readonly Lazy<bool> Native = new(LoadNative);
    private AVFormatContext* _format;
    private AVCodecContext* _codec;
    private AVPacket* _packet;
    private AVFrame* _frame;
    private AVStream* _stream;
    private SwsContext* _scale;
    private SwrContext* _resample;
    private AVChannelLayout _audioLayout;
    private AVSampleFormat _audioFormat;
    private int _audioRate;
    private bool _draining;
    private bool _ended;
    private readonly double _origin;
    private readonly double _frameInterval;
    private double _nextPts;
    private double? _audioEnd;
    private double _seek;
    private bool _preroll;
    private readonly byte*[] _sourcePlanes = new byte*[8];
    private readonly int[] _sourceStrides = new int[8];
    private readonly byte*[] _outputPlanes = new byte*[4];
    private readonly int[] _outputStrides = new int[4];

    internal double Duration { get; }
    internal bool HasStream => _stream != null;

    internal VideoDecoder(string path, bool audio = false)
    {
        _ = Native.Value;
        try
        {
            AVFormatContext* format = null;
            AVDictionary* options = null;
            try
            {
                Check(ffmpeg.av_dict_set(&options, "protocol_whitelist", "file", 0), "set local file protocol");
                int result = ffmpeg.avformat_open_input(&format, path, null, &options);
                _format = format;
                Check(result, "open video");
            }
            finally { ffmpeg.av_dict_free(&options); }

            Check(ffmpeg.avformat_find_stream_info(_format, null), "read stream information");
            var type = audio ? AVMediaType.AVMEDIA_TYPE_AUDIO : AVMediaType.AVMEDIA_TYPE_VIDEO;
            AVCodec* decoder = null;
            int index = ffmpeg.av_find_best_stream(_format, type, -1, -1, &decoder, 0);
            if (audio && index == ffmpeg.AVERROR_STREAM_NOT_FOUND) return;
            Check(index, audio ? "find audio stream" : "find video stream");
            _stream = _format->streams[index];
            _codec = ffmpeg.avcodec_alloc_context3(decoder);
            _packet = ffmpeg.av_packet_alloc();
            _frame = ffmpeg.av_frame_alloc();
            if (_codec == null || _packet == null || _frame == null) throw new OutOfMemoryException();
            Check(ffmpeg.avcodec_parameters_to_context(_codec, _stream->codecpar), "read codec parameters");
            _codec->pkt_timebase = _stream->time_base;
            Check(ffmpeg.avcodec_open2(_codec, decoder, null), "open decoder");
            _origin = _format->start_time == ffmpeg.AV_NOPTS_VALUE ? 0 : (double)_format->start_time / ffmpeg.AV_TIME_BASE;
            Duration = _format->duration > 0 ? (double)_format->duration / ffmpeg.AV_TIME_BASE :
                _stream->duration > 0 ? VideoTiming.Seconds(_stream->duration, _stream->time_base) : 0;
            var rate = ffmpeg.av_guess_frame_rate(_format, _stream, null);
            _frameInterval = rate.num > 0 && rate.den > 0 ? (double)rate.den / rate.num : 1.0 / 30;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static bool LoadNative()
    {
        if (OperatingSystem.IsWindows())
        {
            var directory = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
            foreach (var library in new[] { "avutil-60", "swresample-6", "avcodec-62", "avformat-62", "swscale-9" })
            {
                var path = Path.Combine(directory, library + ".dll");
                if (!NativeLibrary.TryLoad(path, out _))
                    throw new DllNotFoundException($"Cannot load {path}. Install the FFmpeg 8.1 shared libraries with tools/fetch-ffmpeg.ps1.");
            }
            ffmpeg.RootPath = directory;
        }
        else
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
            ffmpeg.RootPath = Directory.Exists(bundled) ? bundled : "";
        }
        return true;
    }

    internal void Seek(double position)
    {
        if (!HasStream) return;
        long target = VideoTiming.SeekTimestamp(position, _origin, _stream->time_base);
        Check(ffmpeg.av_seek_frame(_format, _stream->index, target, ffmpeg.AVSEEK_FLAG_BACKWARD), "seek video");
        ffmpeg.avcodec_flush_buffers(_codec);
        FreeResampler();
        _draining = _ended = false;
        _nextPts = _seek = position;
        _preroll = true;
        _audioEnd = null;
    }

    private bool Receive()
    {
        if (_ended || !HasStream) return false;
        ffmpeg.av_frame_unref(_frame);
        while (true)
        {
            int result = ffmpeg.avcodec_receive_frame(_codec, _frame);
            if (result == 0) return true;
            if (result == ffmpeg.AVERROR_EOF)
            {
                _ended = true;
                return false;
            }
            if (result != ffmpeg.AVERROR(ffmpeg.EAGAIN) || _draining) Check(result, "receive decoded frame");

            do
            {
                ffmpeg.av_packet_unref(_packet);
                result = ffmpeg.av_read_frame(_format, _packet);
            } while (result == 0 && _packet->stream_index != _stream->index);

            _draining = result == ffmpeg.AVERROR_EOF;
            if (!_draining) Check(result, "read media packet");
            Check(ffmpeg.avcodec_send_packet(_codec, _draining ? null : _packet), "send media packet");
        }
    }

    private double Pts() => _frame->best_effort_timestamp == ffmpeg.AV_NOPTS_VALUE
        ? _nextPts : VideoTiming.Seconds(_frame->best_effort_timestamp, _stream->time_base) - _origin;

    internal VideoFrame? ReadVideo()
    {
        VideoFrame? previous = null;
        try
        {
            while (Receive())
            {
                double pts = Pts();
                var duration = _frame->duration > 0 ? VideoTiming.Seconds(_frame->duration, _stream->time_base) : _frameInterval;
                _nextPts = pts + duration;
                if (!_preroll || VideoTiming.IsDue(_seek, pts) || !VideoTiming.IsDue(_nextPts, _seek))
                {
                    _preroll = false;
                    return ConvertVideo(pts, duration);
                }
                // Keep the terminal image when seeking into an audio tail or to the exact media end.
                if (Duration == 0 || _seek >= Duration - duration || pts + duration >= _seek - duration)
                {
                    previous?.Dispose();
                    previous = ConvertVideo(pts, duration);
                }
            }
            _preroll = false;
            var terminal = previous;
            previous = null;
            return terminal;
        }
        finally { previous?.Dispose(); }
    }

    private VideoFrame ConvertVideo(double pts, double duration)
    {
        int width = _frame->width, height = _frame->height;
        if (width <= 0 || height <= 0 || width > 8192 || height > 8192)
            throw new InvalidDataException($"Unsupported video size {width}x{height}.");
        var format = (AVPixelFormat)_frame->format;
        _scale = ffmpeg.sws_getCachedContext(_scale, width, height, format, width, height,
            AVPixelFormat.AV_PIX_FMT_RGBA, (int)SwsFlags.SWS_BILINEAR, null, null, null);
        if (_scale == null) throw new InvalidOperationException("FFmpeg could not create the video converter.");
        var descriptor = ffmpeg.av_pix_fmt_desc_get(format);
        bool rgb = descriptor != null && (descriptor->flags & ffmpeg.AV_PIX_FMT_FLAG_RGB) != 0;
        bool full = rgb || format is AVPixelFormat.AV_PIX_FMT_YUVJ420P or AVPixelFormat.AV_PIX_FMT_YUVJ422P
            or AVPixelFormat.AV_PIX_FMT_YUVJ444P or AVPixelFormat.AV_PIX_FMT_YUVJ440P or AVPixelFormat.AV_PIX_FMT_YUVJ411P;
        var color = VideoColor.From(_frame->colorspace, _frame->color_range, height, full);
        var coefficients = *(int_array4*)ffmpeg.sws_getCoefficients(color.Matrix);
        Check(ffmpeg.sws_setColorspaceDetails(_scale, in coefficients, color.FullRange ? 1 : 0,
            in coefficients, 1, 0, 1 << 16, 1 << 16), "set video color matrix");

        for (uint plane = 0; plane < 8; plane++)
        {
            _sourcePlanes[plane] = _frame->data[plane];
            _sourceStrides[plane] = _frame->linesize[plane];
        }

        // The pooled buffer includes padding for libswscale's SIMD stores after the final row.
        var frame = new VideoFrame(pts, duration, width, height);
        try
        {
            fixed (byte* destination = frame.Pixels)
            {
                _outputPlanes[0] = destination;
                _outputStrides[0] = width * 4;
                int rows = ffmpeg.sws_scale(_scale, _sourcePlanes, _sourceStrides, 0, height, _outputPlanes, _outputStrides);
                if (rows != height) throw new InvalidDataException($"FFmpeg wrote {rows} of {height} rows.");
            }
            return frame;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }

    internal VideoAudioFrame? ReadAudio()
    {
        if (!HasStream) return null;
        while (true)
        {
            bool decoded = Receive();
            if (!decoded && _resample == null) return null;
            if (decoded) EnsureResampler();

            double pts = decoded ? Pts() : _nextPts;
            int input = decoded ? _frame->nb_samples : 0;
            if (decoded) _nextPts = pts + (double)input / _frame->sample_rate;
            var capacity = ffmpeg.swr_get_out_samples(_resample, input);
            Check(capacity, "size resampled audio");
            if (capacity == 0) return null;
            var samples = GC.AllocateUninitializedArray<short>(checked(capacity * 2));
            int frames;
            fixed (short* data = samples)
            {
                byte* output = (byte*)data;
                frames = ffmpeg.swr_convert(_resample, &output, capacity, decoded ? _frame->extended_data : null, input);
                Check(frames, "resample audio");
            }
            if (frames == 0)
            {
                if (!decoded) return null;
                continue;
            }

            // Preserve stream offsets while avoiding timestamp rounding between contiguous PCM blocks.
            if (_audioEnd is { } end && (!decoded || Math.Abs(pts - end) < 0.02)) pts = end;
            _audioEnd = pts + (double)frames / VideoAudioFrame.SampleRate;
            if (_preroll && pts < _seek)
            {
                int skip = (int)Math.Min(frames, Math.Ceiling((_seek - pts) * VideoAudioFrame.SampleRate));
                if (skip == frames) continue;
                samples.AsSpan(skip * 2, (frames - skip) * 2).CopyTo(samples);
                pts += (double)skip / VideoAudioFrame.SampleRate;
                frames -= skip;
            }
            _preroll = false;
            return new VideoAudioFrame(pts, samples, frames);
        }
    }

    private void EnsureResampler()
    {
        var layout = _audioLayout;
        var format = (AVSampleFormat)_frame->format;
        int rate = _frame->sample_rate;
        if (_resample != null && rate == _audioRate && format == _audioFormat &&
            ffmpeg.av_channel_layout_compare(&layout, &_frame->ch_layout) == 0) return;

        FreeResampler();
        fixed (AVChannelLayout* source = &_audioLayout)
            Check(ffmpeg.av_channel_layout_copy(source, &_frame->ch_layout), "copy audio layout");
        _audioFormat = format;
        _audioRate = rate;
        AVChannelLayout stereo;
        ffmpeg.av_channel_layout_default(&stereo, 2);
        SwrContext* resample = null;
        try
        {
            int result = ffmpeg.swr_alloc_set_opts2(&resample, &stereo, AVSampleFormat.AV_SAMPLE_FMT_S16,
                VideoAudioFrame.SampleRate, &_frame->ch_layout, format, rate, 0, null);
            _resample = resample;
            Check(result, "allocate audio resampler");
            Check(ffmpeg.swr_init(_resample), "initialize audio resampler");
        }
        finally { ffmpeg.av_channel_layout_uninit(&stereo); }
    }

    internal static void Check(int result, string operation)
    {
        if (result >= 0) return;
        byte* message = stackalloc byte[256];
        ffmpeg.av_strerror(result, message, 256);
        throw new InvalidDataException($"FFmpeg could not {operation}: {Marshal.PtrToStringUTF8((nint)message)} ({result}).");
    }

    private void FreeResampler()
    {
        var resample = _resample;
        ffmpeg.swr_free(&resample);
        _resample = null;
        fixed (AVChannelLayout* layout = &_audioLayout) ffmpeg.av_channel_layout_uninit(layout);
    }

    public void Dispose()
    {
        var frame = _frame;
        var packet = _packet;
        var codec = _codec;
        var format = _format;
        ffmpeg.av_frame_free(&frame);
        ffmpeg.av_packet_free(&packet);
        ffmpeg.avcodec_free_context(&codec);
        ffmpeg.avformat_close_input(&format);
        ffmpeg.sws_freeContext(_scale);
        FreeResampler();
    }
}
