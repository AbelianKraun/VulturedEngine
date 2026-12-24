using System.Globalization;
using Vultured;
using Vultured.Testing;

// Compare a reference and an actual PNG.
// Prints one line, writes the difference image if asked, and exits 0 (match), 1 (too different) or 2 (cannot compare).
if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: RenderCompare <reference.png> <actual.png> [--diff <diff.png> --threshold N --max-fraction F --min-psnr DB]");
    return 2;
}

string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
var threshold = int.Parse(Option("--threshold") ?? "8", CultureInfo.InvariantCulture);
var maxFraction = double.Parse(Option("--max-fraction") ?? "0.002", CultureInfo.InvariantCulture);
var minPsnr = double.Parse(Option("--min-psnr") ?? "35", CultureInfo.InvariantCulture);
var diffPath = Option("--diff");

try
{
    var reference = Picture.Load(args[0]);
    var actual = Picture.Load(args[1]);
    var result = ImageComparer.Compare(reference, actual, threshold, out var diff, makeDiff: diffPath is not null);
    if (diffPath is not null) PngEncoder.Save(diffPath, diff!.Width, diff.Height, diff.Rgba);

    var pass = result.DifferingFraction <= maxFraction && result.Psnr >= minPsnr;
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{(pass ? "PASS" : "FAIL")} differing={result.DifferingPixels}/{result.TotalPixels} ({result.DifferingFraction * 100:F4}%, limit {maxFraction * 100:F4}%) psnr={result.Psnr:F2} dB (min {minPsnr:F1}) maxdiff={result.MaxChannelDifference}"));
    return pass ? 0 : 1;
}
catch (Exception e) when (e is ArgumentException or FormatException or OverflowException or IOException or InvalidOperationException)
{
    Console.Error.WriteLine($"FAIL cannot compare: {e.Message}");
    return 2;
}
