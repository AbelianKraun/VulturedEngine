using System.Globalization;
using Vultured;
using Vultured.Testing;

// Compare a reference and an actual PNG, or every pair of a list.
// Prints one line per pair, writes the difference images if asked, and exits 0 (all match), 1 (too different) or 2 (cannot compare).
if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: RenderCompare <reference.png> <actual.png> [--diff <diff.png>] [limits]");
    Console.Error.WriteLine("       RenderCompare --list <file with reference.png|actual.png|diff.png lines> [limits]");
    Console.Error.WriteLine("Limits: --threshold N --max-fraction F --min-psnr DB");
    return 2;
}

string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
var threshold = int.Parse(Option("--threshold") ?? "8", CultureInfo.InvariantCulture);
var maxFraction = double.Parse(Option("--max-fraction") ?? "0.002", CultureInfo.InvariantCulture);
var minPsnr = double.Parse(Option("--min-psnr") ?? "35", CultureInfo.InvariantCulture);

if (Option("--list") is not { } list)
{
    var (line, code) = Compare(args[0], args[1], Option("--diff"));
    (code == 2 ? Console.Error : Console.Out).WriteLine(line);
    return code;
}

var results = File.ReadAllLines(list).AsParallel().AsOrdered()
    .Select(static line => line.Split('|')).Select(pair => Compare(pair[0], pair[1], pair[2])).ToArray();
foreach (var (line, _) in results) Console.WriteLine(line);
return results.Select(static result => result.Code).DefaultIfEmpty().Max();

(string Line, int Code) Compare(string referencePath, string actualPath, string? diffPath)
{
    try
    {
        var result = ImageComparer.Compare(Picture.Load(referencePath), Picture.Load(actualPath), threshold, out var diff, makeDiff: diffPath is not null);
        if (diffPath is not null) PngEncoder.Save(diffPath, diff!.Width, diff.Height, diff.Rgba);

        var pass = result.DifferingFraction <= maxFraction && result.Psnr >= minPsnr;
        return (string.Create(CultureInfo.InvariantCulture,
            $"{(pass ? "PASS" : "FAIL")} differing={result.DifferingPixels}/{result.TotalPixels} ({result.DifferingFraction * 100:F4}%, limit {maxFraction * 100:F4}%) psnr={result.Psnr:F2} dB (min {minPsnr:F1}) maxdiff={result.MaxChannelDifference}"),
            pass ? 0 : 1);
    }
    catch (Exception e) when (e is ArgumentException or FormatException or OverflowException or IOException or InvalidOperationException)
    {
        return ($"FAIL cannot compare: {e.Message}", 2);
    }
}
