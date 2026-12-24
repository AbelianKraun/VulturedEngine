using System.Globalization;

namespace Vultured;

/// <summary>Whether a texture keeps only the mip levels it is seen at.</summary>
public enum TextureStreamingMode
{
    /// <summary>
    /// Streams a filtered image with mip levels whose longest side is over 512 texels. Images with sprite regions, pixel art
    /// and smaller images stay whole.
    /// </summary>
    Automatic,
    /// <summary>Streams at any size. Only an image with mip levels and without sprite regions can.</summary>
    Streamed,
    /// <summary>Always whole: lookup tables and images a script reads.</summary>
    Resident,
}

/// <summary>How a texture streams, from its import settings.</summary>
/// <param name="Priority">
/// How many mip levels sharper than the others it stays when the memory budget runs out, from -8 to 8.
/// </param>
/// <param name="MinimumMip">
/// The smallest mip level it is ever drawn from, with those below it: 0 keeps the whole texture and 2 at least a quarter of
/// each side. Null keeps the levels of up to 64 texels.
/// </param>
public sealed record TextureStreamingSettings(TextureStreamingMode Mode = TextureStreamingMode.Automatic, int Priority = 0, int? MinimumMip = null)
{
    public const int MaxPriority = 8, MaxMinimumMip = 14;
    /// <summary>The longest side of the levels that never leave memory.</summary>
    internal const int TailSize = 64;
    /// <summary>The longest side up to which <see cref="TextureStreamingMode.Automatic"/> keeps a texture whole.</summary>
    internal const int AutomaticSize = 512;

    public static TextureStreamingSettings Default { get; } = new();

    /// <exception cref="ArgumentException">A value is out of its range.</exception>
    internal void Validate()
    {
        if (!Enum.IsDefined(Mode)) throw new ArgumentException("Choose Automatic, Streamed or Resident for the texture streaming.");
        if (Math.Abs((long)Priority) > MaxPriority) throw new ArgumentException($"The streaming priority must be from -{MaxPriority} to {MaxPriority}.");
        if (MinimumMip is < 0 or > MaxMinimumMip) throw new ArgumentException($"The minimum mip must be from 0 to {MaxMinimumMip}.");
    }

    /// <summary>The coarsest level that stays in memory with all below it.</summary>
    internal int Tail(int width, int height, int levels)
    {
        if (MinimumMip is { } minimum) return Math.Min(minimum, levels - 1);
        var level = 0;
        while (level < levels - 1 && Math.Max(width, height) >> level > TailSize) level++;
        return level;
    }

    /// <summary>Why a texture with these settings stays whole in memory, or null when it streams.</summary>
    internal string? Obstacle(int width, int height, int levels, TextureSampling sampling, bool sprites)
    {
        if (Mode == TextureStreamingMode.Resident) return "Its import settings keep it whole.";
        if (levels < 2) return "It has no mip levels.";
        if (sprites) return "It has sprite regions, which are always drawn whole.";
        if (Mode == TextureStreamingMode.Automatic)
        {
            if (sampling.Filter == TextureFilter.Point) return "It is pixel art.";
            if (Math.Max(width, height) <= AutomaticSize) return $"No side is over {AutomaticSize} texels.";
        }
        return Tail(width, height, levels) == 0 ? "Its minimum mip keeps it whole." : null;
    }

    /// <summary>As the metadata of a cooked texture holds it.</summary>
    internal string Write() => string.Create(CultureInfo.InvariantCulture, $"{Mode} {Priority} {(MinimumMip is { } mip ? mip : "-")}");

    internal static TextureStreamingSettings Read(string text) =>
        text.Split(' ') is [var mode, var priority, var minimum]
        && Enum.TryParse<TextureStreamingMode>(mode, out var parsedMode)
        && int.TryParse(priority, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsedPriority)
            ? new(parsedMode, parsedPriority, int.TryParse(minimum, NumberStyles.None, CultureInfo.InvariantCulture, out var mip) ? mip : null)
            : Default;
}
