using System.Numerics;

namespace Vultured;

/// <summary>Where <c>App.Captures</c> puts a file. In the browser every file is offered as a download.</summary>
public enum CaptureFolder
{
    /// <summary>A folder named after the game in the player's Pictures, or in Videos for a clip.</summary>
    Pictures,

    /// <summary>The folder Captures beside the game's saves.</summary>
    Saves,
}

public enum PhotoFrameStyle
{
    None,
    /// <summary>A band of one width around the picture.</summary>
    Border,
    /// <summary>Bands above and below that leave a 2.39:1 picture.</summary>
    Cinema,
    /// <summary>An instant photograph: a narrow edge and a wide one below, with room for the caption.</summary>
    Instant,
}

public enum PhotoCorner
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

/// <summary>What is drawn over a picture: an edge, a logo and a caption. Sizes are shares of the picture's height, so they look the same at every size.</summary>
public sealed record PhotoFrame
{
    public PhotoFrameStyle Style { get; init; }
    /// <summary>Width of the edge, from 0 to 0.25.</summary>
    public float Width { get; init; } = 0.03f;
    /// <summary>sRGB colour and opacity of the edge.</summary>
    public Vector4 Color { get; init; } = new(0.97f, 0.97f, 0.95f, 1);
    /// <summary>A texture under Assets/, such as <c>Textures/logo.png</c>, or null for no logo.</summary>
    public string? Logo { get; init; }
    public PhotoCorner LogoCorner { get; init; } = PhotoCorner.BottomRight;
    /// <summary>Height of the logo, from 0.01 to 1.</summary>
    public float LogoSize { get; init; } = 0.1f;
    public float LogoOpacity { get; init; } = 0.9f;
    /// <summary>A line of text at the bottom left, on the edge when there is one.</summary>
    public string? Caption { get; init; }

    internal bool Draws => Style != PhotoFrameStyle.None || Logo is not null || !string.IsNullOrEmpty(Caption);

    internal void Validate()
    {
        if (!Enum.IsDefined(Style) || !Enum.IsDefined(LogoCorner)) throw new ArgumentException("The photo frame has an unknown style or corner.");
        if (!(Width is >= 0 and <= 0.25f)) throw new ArgumentException("The width of a photo frame must be from 0 to 0.25.");
        if (!(LogoSize is >= 0.01f and <= 1)) throw new ArgumentException("The size of a photo logo must be from 0.01 to 1.");
        if (!(LogoOpacity is >= 0 and <= 1)) throw new ArgumentException("The opacity of a photo logo must be from 0 to 1.");
        if (!float.IsFinite(Color.LengthSquared())) throw new ArgumentException("The colour of a photo frame must be finite.");
    }
}

/// <summary>How <c>App.Captures.TakePicture</c> takes a picture.</summary>
public sealed record PictureSettings
{
    internal const int MaxSize = 16384;

    /// <summary>Pixels of the file. With one of the two the other follows the shape of the screen; with neither it is the size of the screen times <see cref="Scale"/>.</summary>
    public int? Width { get; init; }
    public int? Height { get; init; }

    /// <summary>Multiplies the size of the screen, from 0.1 to 8, when <see cref="Width"/> and <see cref="Height"/> are null.</summary>
    public float Scale { get; init; } = 1;

    /// <summary>Draws the scene at twice the size and shrinks it, for smoother edges and finer detail.</summary>
    public bool Supersampled { get; init; }

    /// <summary>Leaves the game's own drawing and GUI in. Such a picture shows the screen, so it cannot be larger than it.</summary>
    public bool IncludeHud { get; init; }

    public PhotoFrame Frame { get; init; } = new();
    public CaptureFolder Folder { get; init; }

    /// <summary>The name of the file without its extension; null names it after the game and the time. A name that is taken gets a number.</summary>
    public string? FileName { get; init; }

    internal void Validate()
    {
        CaptureNames.CheckSize(Width, nameof(Width), MaxSize);
        CaptureNames.CheckSize(Height, nameof(Height), MaxSize);
        if (!(Scale is >= 0.1f and <= 8)) throw new ArgumentException("The scale of a picture must be from 0.1 to 8.");
        if (IncludeHud && Supersampled) throw new ArgumentException("A picture with the HUD shows the screen, so it cannot be supersampled.");
        if (!Enum.IsDefined(Folder)) throw new ArgumentException("Unknown capture folder.");
        CaptureNames.CheckName(FileName);
        ArgumentNullException.ThrowIfNull(Frame);
        Frame.Validate();
    }

    /// <summary>The size of the file for a screen of the given size.</summary>
    internal (int Width, int Height) Size(int screenWidth, int screenHeight) => (Width, Height) switch
    {
        ({ } width, { } height) => (width, height),
        ({ } width, null) => (width, CaptureNames.Pixels((double)width * screenHeight / screenWidth)),
        (null, { } height) => (CaptureNames.Pixels((double)height * screenWidth / screenHeight), height),
        _ => (CaptureNames.Pixels(screenWidth * (double)Scale), CaptureNames.Pixels(screenHeight * (double)Scale)),
    };
}

public enum ClipFormat
{
    /// <summary>MP4 with H.264, else WebM with VP9, else MP4 with MPEG-4, else pictures: the first that this computer can write.</summary>
    Auto,
    Mp4,
    WebM,
    /// <summary>A folder with one PNG per frame and the sound as audio.wav. Desktop only.</summary>
    Images,
}

/// <summary>How <c>App.Captures</c> records video.</summary>
public sealed record ClipSettings
{
    /// <summary>
    /// Pixels of the video, rounded to even numbers. With one of the two the other follows the shape of the screen; with
    /// neither it is the size of the screen, at most 1080 pixels high. A screen of another shape gets black bars.
    /// </summary>
    public int? Width { get; init; }
    public int? Height { get; init; }

    /// <summary>Frames per second, from 1 to 120. A game that runs slower gives fewer.</summary>
    public int FrameRate { get; init; } = 30;

    /// <summary>Megabits per second of the picture, or null to choose them from the size and the frame rate.</summary>
    public float? Bitrate { get; init; }

    public bool Audio { get; init; } = true;

    /// <summary>Records what the game draws over the scene too: its GUI and its Canvas2D.</summary>
    public bool IncludeHud { get; init; } = true;

    public ClipFormat Format { get; init; }
    public CaptureFolder Folder { get; init; }

    /// <summary>As <see cref="PictureSettings.FileName"/>.</summary>
    public string? FileName { get; init; }

    internal void Validate()
    {
        CaptureNames.CheckSize(Width, nameof(Width), 7680);
        CaptureNames.CheckSize(Height, nameof(Height), 7680);
        if (FrameRate is < 1 or > 120) throw new ArgumentException("The frame rate of a clip must be from 1 to 120.");
        if (Bitrate is { } rate && !(rate is >= 0.1f and <= 400)) throw new ArgumentException("The bit rate of a clip must be from 0.1 to 400 megabits per second.");
        if (!Enum.IsDefined(Format) || !Enum.IsDefined(Folder)) throw new ArgumentException("Unknown clip format or folder.");
        CaptureNames.CheckName(FileName);
    }

    internal (int Width, int Height) Size(int screenWidth, int screenHeight)
    {
        var height = Height ?? (Width is { } given ? (double)given * screenHeight / screenWidth : Math.Min(screenHeight, 1080));
        var width = Width ?? height * screenWidth / screenHeight;
        return (Even(width), Even(height));

        static int Even(double size) => Math.Max(16, (int)Math.Round(size / 2) * 2);
    }

    internal long BitsPerSecond(int width, int height) => Bitrate is { } megabits
        ? (long)(megabits * 1_000_000d) : Math.Max(1_000_000, (long)(width * (double)height * FrameRate * 0.12));
}

/// <summary>A file that <c>App.Captures</c> saved.</summary>
/// <param name="Path">The whole path; the folder of an image sequence; in the browser the name of the download.</param>
public sealed record CaptureResult(string Path, int Width, int Height, long Bytes)
{
    /// <summary>Length of a clip in seconds, 0 for a picture.</summary>
    public double Seconds { get; init; }
    public int Frames { get; init; } = 1;
    /// <summary>Frames left out because the computer could not encode them in time.</summary>
    public int DroppedFrames { get; init; }
    /// <summary>What wrote it, such as <c>png</c>, <c>h264_nvenc</c> or the MIME type of a browser's recorder.</summary>
    public string Encoder { get; init; } = "png";
}

/// <summary>What recording costs, from <c>App.Captures.Stats</c>.</summary>
/// <param name="Encoder">The encoder in use, or empty until the first frame reached it.</param>
/// <param name="CaptureMilliseconds">Time a recorded frame takes from the game's thread, on average. The copy on the graphics card is the line "Clip capture" of the renderer's timings.</param>
/// <param name="EncodeMilliseconds">Time a recorded frame takes on the encoder's own thread, on average. The browser does not tell.</param>
public readonly record struct ClipStats(string Encoder, int Frames, int DroppedFrames, double CaptureMilliseconds, double EncodeMilliseconds);

internal static class CaptureNames
{
    internal static int Pixels(double size) => (int)Math.Clamp(Math.Round(size), 1, PictureSettings.MaxSize);

    internal static void CheckSize(int? size, string name, int most)
    {
        if (size is { } pixels && (pixels < 16 || pixels > most)) throw new ArgumentException($"{name} must be from 16 to {most} pixels.");
    }

    internal static void CheckName(string? name)
    {
        if (name is null) return;
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.AsSpan().ContainsAny("/\\:*?\"<>|"))
            throw new ArgumentException($"'{name}' is not a file name. Leave out the folder and the extension.");
    }

    /// <summary>The name for a file taken now.</summary>
    internal static string Now(string game) => FormattableString.Invariant($"{game} {DateTime.Now:yyyy-MM-dd HH-mm-ss}");
}
