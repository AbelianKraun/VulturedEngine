using System.Text.RegularExpressions;

namespace Vultured.Editor;

/// <summary>The project's C# does not compile. The message is the compiler's whole output.</summary>
internal sealed class ScriptCompileException(string output, Problem[] problems) : InvalidOperationException(output)
{
    public Problem[] Problems { get; } = problems;
}

/// <summary>Reads the errors and warnings out of the output of <c>dotnet build</c>.</summary>
internal static partial class ScriptDiagnostics
{
    /// <param name="root">The project folder the paths in <paramref name="output"/> are in.</param>
    /// <param name="failed">Whether the build failed, which needs an error even when the output names none.</param>
    public static Problem[] Parse(string output, string root, bool failed)
    {
        var problems = new List<Problem>();
        foreach (var line in output.Split('\n'))
        {
            var match = Diagnostic().Match(line.TrimEnd('\r'));
            if (!match.Success) continue;
            var error = match.Groups["level"].Value == "error";
            var place = SourceLink.Find(match.Groups["origin"].Value);
            var problem = new Problem(ProblemOrigin.Compile, ProblemSource.Scripts, error ? LogLevel.Error : LogLevel.Warning, match.Groups["message"].Value)
            {
                Code = match.Groups["code"].Value,
                File = place is { } link ? Relative(root, link.File) : null,
                Line = place?.Line ?? 0,
                Column = place?.Column ?? 0,
                BlocksPlay = error,
            };
            // MSBuild repeats every diagnostic in its summary.
            if (!problems.Any(known => known.Identity.Equals(problem.Identity))) problems.Add(problem);
        }
        if (failed && !problems.Any(problem => problem.BlocksPlay))
            problems.Add(new(ProblemOrigin.Compile, ProblemSource.Scripts, LogLevel.Error, output.Length > 0 ? output : "The C# build failed without a message.") { BlocksPlay = true });
        return [.. problems];
    }

    /// <summary>The first error of a build that failed, and how many more there are.</summary>
    public static string Summary(IEnumerable<Problem> problems)
    {
        var errors = problems.Where(problem => problem.BlocksPlay).ToArray();
        return errors.Length switch
        {
            0 => "The C# build failed without a message.",
            1 => errors[0].Brief(),
            var count => $"{errors[0].Brief()} ({count - 1} more in Problems)",
        };
    }

    /// <summary><paramref name="file"/> relative to <paramref name="root"/> with '/' separators, or unchanged outside it.</summary>
    public static string Relative(string root, string file)
    {
        if (!Path.IsPathFullyQualified(file)) return file.Replace('\\', '/');
        var relative = Path.GetRelativePath(root, file);
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? file : relative.Replace('\\', '/');
    }

    // Origin(12,5): error CS1002: ; expected [Project]
    [GeneratedRegex(@"\A\s*(?<origin>.*?)\s*:\s+(?<level>error|warning)\s+(?<code>[A-Z]+\d+)\s*:\s*(?<message>.*?)(?:\s+\[[^\[\]]+\])?\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Diagnostic();
}
