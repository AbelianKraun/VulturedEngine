using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Vultured.Editor;

/// <summary>How a test of the game ended. Error means that it could not run: its scene did not start or the game crashed.</summary>
internal enum GameTestOutcome { Passed, Failed, TimedOut, Error }

/// <summary>A picture that a test compared with its reference. The files are relative to the results folder.</summary>
/// <param name="Actual">What the game drew, kept when the pictures differ.</param>
/// <param name="Psnr">In dB; null for identical pictures and for pictures that were not compared.</param>
/// <param name="Updated">The run wrote the reference instead of comparing.</param>
internal sealed record GameTestImage(string Name, bool Passed, string? Actual = null, string? Reference = null, string? Diff = null,
    double DifferingFraction = 0, double? Psnr = null, bool Updated = false);

/// <param name="Seconds">Real time from the first frame of the scene.</param>
/// <param name="Frames">Frames the game ran.</param>
/// <param name="Trace">The lines of the project that led to the failure, innermost first.</param>
/// <param name="Log">The log of the game, relative to the results folder.</param>
/// <param name="Capture">The picture of the game when the test failed, relative to the results folder.</param>
internal sealed record GameTestResult(string Name, string Scene, GameTestOutcome Outcome, double Seconds, int Frames,
    string? Message, ProblemFrame[] Trace, string Log, string? Capture, GameTestImage[] Images)
{
    public bool Passed => Outcome == GameTestOutcome.Passed;
}

/// <summary>The results of a run, as results.json holds them.</summary>
/// <param name="Output">The results folder.</param>
internal sealed record GameTestReport(string Output, int Total, int Passed, int Failed, double Seconds, GameTestResult[] Tests)
{
    public const string JsonFile = "results.json";
    public const string JUnitFile = "junit.xml";

    private static readonly JsonSerializerOptions Indented = new(Workspace.Json) { WriteIndented = true };

    public static GameTestReport Create(string output, IReadOnlyCollection<GameTestResult> tests)
    {
        var passed = tests.Count(test => test.Passed);
        return new(output, tests.Count, passed, tests.Count - passed, tests.Sum(test => test.Seconds), [.. tests]);
    }

    /// <summary>Writes the results for programs and for the reports of CI services.</summary>
    public void Write(string suite)
    {
        File.WriteAllText(Path.Combine(Output, JsonFile), JsonSerializer.Serialize(this, Indented));
        File.WriteAllText(Path.Combine(Output, JUnitFile), "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + JUnit(suite) + "\n", new UTF8Encoding(false));
    }

    /// <summary>The last results in <paramref name="output"/>, or null when there are none that can be read.</summary>
    public static GameTestReport? Read(string output)
    {
        try { return JsonSerializer.Deserialize<GameTestReport>(File.ReadAllText(Path.Combine(output, JsonFile)), Workspace.Json); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal XElement JUnit(string suite)
    {
        var errors = Tests.Count(test => test.Outcome == GameTestOutcome.Error);
        return new XElement("testsuites", Counts(), new XElement("testsuite", new XAttribute("name", Printable(suite)), Counts(), new XAttribute("skipped", 0),
            Tests.Select(test => new XElement("testcase",
                new XAttribute("classname", test.Name[..test.Name.LastIndexOf('.')]), new XAttribute("name", test.Name[(test.Name.LastIndexOf('.') + 1)..]),
                new XAttribute("time", Number(test.Seconds)),
                test.Passed ? null : new XElement(test.Outcome == GameTestOutcome.Error ? "error" : "failure",
                    new XAttribute("type", test.Outcome), new XAttribute("message", Printable(test.Message ?? "")), Printable(Details(test))),
                new XElement("system-out", string.Join('\n', Files(test)))))));

        object[] Counts() => [new XAttribute("tests", Total), new XAttribute("failures", Failed - errors), new XAttribute("errors", errors),
            new XAttribute("time", Number(Seconds))];
    }

    private static string Details(GameTestResult test) => string.Join('\n',
        test.Trace.Select(frame => $"at {frame.Method} in {frame.File}:line {frame.Line}").Prepend(test.Message));

    private static IEnumerable<string> Files(GameTestResult test) => new[] { test.Log, test.Capture }
        .Concat(test.Images.SelectMany(image => new[] { image.Actual, image.Reference, image.Diff })).OfType<string>();

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>XML has no way to write most control characters.</summary>
    private static string Printable(string text) => string.Concat(text.Select(c => System.Xml.XmlConvert.IsXmlChar(c) || char.IsSurrogate(c) ? c : '?'));
}
