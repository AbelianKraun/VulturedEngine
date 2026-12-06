using FFmpeg.AutoGen;

namespace Vultured;

internal static class VideoTiming
{
    internal static double Seconds(long ticks, AVRational timeBase) =>
        (double)ticks * timeBase.num / timeBase.den;

    internal static long SeekTimestamp(double seconds, double origin, AVRational timeBase) =>
        checked((long)Math.Floor((seconds + origin) * timeBase.den / timeBase.num));

    internal static bool IsDue(double pts, double clock) => pts <= clock + 0.000001;

    internal static double Advance(double position, double elapsed, float rate, double? audioClock) =>
        audioClock.HasValue ? Math.Max(position, audioClock.Value) : position + elapsed * rate;
}

internal readonly record struct VideoColor(int Matrix, bool FullRange)
{
    internal static VideoColor From(AVColorSpace space, AVColorRange range, int height, bool fullByFormat) =>
        new(space switch
        {
            AVColorSpace.AVCOL_SPC_BT709 => ffmpeg.SWS_CS_ITU709,
            AVColorSpace.AVCOL_SPC_SMPTE170M or AVColorSpace.AVCOL_SPC_BT470BG => ffmpeg.SWS_CS_ITU601,
            AVColorSpace.AVCOL_SPC_FCC => ffmpeg.SWS_CS_FCC,
            AVColorSpace.AVCOL_SPC_SMPTE240M => ffmpeg.SWS_CS_SMPTE240M,
            AVColorSpace.AVCOL_SPC_BT2020_NCL or AVColorSpace.AVCOL_SPC_BT2020_CL => ffmpeg.SWS_CS_BT2020,
            _ => height > 576 ? ffmpeg.SWS_CS_ITU709 : ffmpeg.SWS_CS_ITU601,
        }, range == AVColorRange.AVCOL_RANGE_JPEG ||
           (range == AVColorRange.AVCOL_RANGE_UNSPECIFIED && fullByFormat));
}
