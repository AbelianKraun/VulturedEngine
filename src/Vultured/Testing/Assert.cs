using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vultured.Testing;

/// <summary>Why a <see cref="GameTest"/> failed. <see cref="Assert"/> throws it; any other exception fails a test as well.</summary>
public sealed class TestFailedException(string message) : Exception(message);

/// <summary>Checks for a <see cref="GameTest"/>. A check that does not hold fails the test at that line.</summary>
public static class Assert
{
    [DoesNotReturn]
    public static void Fail(string message) => throw new TestFailedException(message);

    /// <param name="message">What is wrong when the condition is false. Without it the failure shows the condition itself.</param>
    public static void True([DoesNotReturnIf(false)] bool condition, string? message = null, [CallerArgumentExpression(nameof(condition))] string expression = "")
    {
        if (!condition) Fail(message ?? $"Expected {expression} to be true.");
    }

    /// <inheritdoc cref="True"/>
    public static void False([DoesNotReturnIf(true)] bool condition, string? message = null, [CallerArgumentExpression(nameof(condition))] string expression = "")
    {
        if (condition) Fail(message ?? $"Expected {expression} to be false.");
    }

    /// <summary>Compares two values, and the items of two arrays or lists in order.</summary>
    public static void Equal<T>(T expected, T actual, [CallerArgumentExpression(nameof(actual))] string expression = "")
    {
        if (!Same(expected, actual)) Fail($"Expected {expression} to be {Show(expected)}, but it is {Show(actual)}.");
    }

    public static void NotEqual<T>(T unexpected, T actual, [CallerArgumentExpression(nameof(actual))] string expression = "")
    {
        if (Same(unexpected, actual)) Fail($"Expected {expression} to be other than {Show(unexpected)}.");
    }

    /// <summary>Checks a number that a simulation reached, which rarely is exact.</summary>
    public static void Near(double expected, double actual, double tolerance = 0.01, [CallerArgumentExpression(nameof(actual))] string expression = "")
    {
        // Not a number is near nothing.
        if (!(Math.Abs(expected - actual) <= tolerance)) Fail($"Expected {expression} to be {Show(expected)} within {Show(tolerance)}, but it is {Show(actual)}.");
    }

    /// <summary>Checks that two points are at most <paramref name="tolerance"/> apart.</summary>
    public static void Near(Vector3 expected, Vector3 actual, float tolerance = 0.01f, [CallerArgumentExpression(nameof(actual))] string expression = "")
    {
        var distance = Vector3.Distance(expected, actual);
        if (!(distance <= tolerance)) Fail($"Expected {expression} to be {Show(expected)} within {Show(tolerance)}, but it is {Show(actual)}, {Show(distance)} away.");
    }

    public static void InRange<T>(T actual, T low, T high, [CallerArgumentExpression(nameof(actual))] string expression = "") where T : IComparable<T>
    {
        if (actual.CompareTo(low) < 0 || actual.CompareTo(high) > 0) Fail($"Expected {expression} to be from {Show(low)} to {Show(high)}, but it is {Show(actual)}.");
    }

    /// <returns>The value, which is not null.</returns>
    public static T NotNull<T>([NotNull] T? value, [CallerArgumentExpression(nameof(value))] string expression = "") where T : class
    {
        if (value is null) Fail($"Expected {expression} to have a value, but it is null.");
        return value;
    }

    /// <summary>Checks that a replay did exactly what its recording has, up to its end.</summary>
    public static void Matches(SessionResult replay)
    {
        ArgumentNullException.ThrowIfNull(replay);
        if (replay.Divergence is { } divergence) Fail($"The game goes another way than the recording from {divergence}.");
        if (!replay.Finished) Fail(FormattableString.Invariant($"The replay was stopped after {replay.Seconds:0.00} s, before its end."));
    }

    /// <summary>Checks that the scripts reported no problem through <c>App.Problems</c>, neither a warning nor an error.</summary>
    public static void NoProblems(AppServices app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.Problems.All.FirstOrDefault(problem => problem.Level >= LogLevel.Warning) is { } found)
            Fail($"The game reported a problem{(found.Node is { } node ? $" on '{node.Name}'" : "")}: {found.Message}");
    }

    private static bool Same<T>(T a, T b) => a is not string && a is IEnumerable first && b is IEnumerable second
        ? first.Cast<object?>().SequenceEqual(second.Cast<object?>()) : EqualityComparer<T>.Default.Equals(a, b);

    private static string Show(object? value) => value switch
    {
        null => "null",
        string text => $"\"{text}\"",
        Node node => $"the node '{node.Name}'",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        IEnumerable items => $"[{string.Join(", ", items.Cast<object?>().Select(Show))}]",
        _ => value.ToString() ?? "",
    };
}
