using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vultured.Editor;

internal enum SessionCheckKind { EndsAt, Reaches, Value }

/// <summary>Something that has to hold when a test plays a recording.</summary>
/// <param name="Node">Name or path of the node.</param>
/// <param name="Position">In world space, for a check of a position.</param>
/// <param name="Member">Behaviour and field or property, such as <c>Door.Open</c>, for a check of a value at the end.</param>
internal sealed record SessionCheck(SessionCheckKind Kind, string Node, Vector3 Position = default, float Tolerance = 0.1f, string Member = "", string Value = "");

/// <summary>Turns a recording into a test of the game, which is C# the user can go on with.</summary>
internal static partial class SessionTests
{
    /// <summary>Copies the recording into the Tests folder and writes a class with one test that plays it.</summary>
    /// <param name="name">Name of the class and of the copy.</param>
    /// <returns>The file of the test, relative to the project.</returns>
    /// <exception cref="ScriptCompileException">A check names something the scripts do not have. Nothing is left behind.</exception>
    public static async Task<string> Create(Workspace project, string recording, string name, IReadOnlyList<SessionCheck> checks, bool same, bool noProblems, CancellationToken token)
    {
        if (!ScriptSources.IsValidName(name)) throw new ArgumentException("Use a PascalCase C# type name such as StuckDoor.");
        if (!same && !noProblems && checks.Count == 0) throw new ArgumentException("A test needs something to check.");
        var session = SessionFiles.Read(recording);
        if (session.Frames == 0) throw new ArgumentException("The recording is empty.");
        var file = $"{ScriptSources.TestRoot}/{name}.cs";
        var copied = $"{SessionFiles.TestFolder}/{name}{SessionRecording.Extension}";
        var target = Path.Combine(project.PathOnDisk, ScriptSources.TestRoot, copied);
        var path = Path.Combine(project.PathOnDisk, file);
        if (File.Exists(path) || File.Exists(target)) throw new IOException($"There already is a test {name}. Choose another name.");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        try
        {
            using (var copy = File.Create(target)) session.Save(copy);
            var sources = new ScriptSources(project);
            sources.Write(file, Source(session, ScriptProject.NamespaceOf(project) ?? ScriptProject.DefaultNamespace, name, copied, checks, same, noProblems), overwrite: false);
            await sources.CompileTests(token);
        }
        catch
        {
            File.Delete(path);
            File.Delete(target);
            throw;
        }
        return file;
    }

    internal static string Source(SessionRecording session, string scriptNamespace, string name, string file, IReadOnlyList<SessionCheck> checks, bool same, bool noProblems)
    {
        var limit = Math.Max(60, Math.Ceiling(session.Duration * 4) + 30);
        var text = new StringBuilder();
        void Line(int depth, string line) => text.Append(' ', depth * 4).AppendLine(line);
        Line(0, "using System.Numerics;");
        Line(0, "using Vultured.Testing;");
        Line(0, "");
        Line(0, $"namespace {scriptNamespace};");
        Line(0, "");
        Line(0, FormattableString.Invariant($"/// <summary>Plays a session of {session.Duration:0.0} s that was recorded on {session.Created.LocalDateTime:yyyy-MM-dd}.</summary>"));
        Line(0, $"public sealed class {name} : GameTest");
        Line(0, "{");
        Line(1, FormattableString.Invariant($"[Test(Scene = {Quote(session.Scene)}, TimeLimit = {limit}, Width = {Math.Clamp(session.Width, 16, 8192)}, Height = {Math.Clamp(session.Height, 16, 8192)})]"));
        Line(1, "public async Task The_recorded_session()");
        Line(1, "{");
        var reached = checks.Where(check => check.Kind == SessionCheckKind.Reaches).ToArray();
        for (var index = 0; index < reached.Length; index++) Line(2, $"var reached{index + 1} = false;");
        if (reached.Length == 0) Line(2, $"var replay = await PlayRecording({Quote(file)});");
        else
        {
            Line(2, $"var replay = await PlayRecording({Quote(file)}, () =>");
            Line(2, "{");
            for (var index = 0; index < reached.Length; index++)
                Line(3, $"reached{index + 1} |= Vector3.Distance(Find({Quote(reached[index].Node)}).WorldMatrix.Translation, {Point(reached[index].Position)}) <= {Number(reached[index].Tolerance)};");
            Line(2, "});");
        }
        Line(2, same ? "Assert.Matches(replay);" : "Assert.True(replay.Finished);");
        if (noProblems) Line(2, "Assert.NoProblems(App);");
        for (var index = 0; index < reached.Length; index++)
            Line(2, $"Assert.True(reached{index + 1}, {Quote(FormattableString.Invariant($"{reached[index].Node} never came to {reached[index].Position}."))});");
        foreach (var check in checks)
            switch (check.Kind)
            {
                case SessionCheckKind.EndsAt:
                    Line(2, $"Assert.Near({Point(check.Position)}, Find({Quote(check.Node)}).WorldMatrix.Translation, {Number(check.Tolerance)});");
                    break;
                case SessionCheckKind.Value:
                    var dot = check.Member.LastIndexOf('.');
                    if (dot <= 0) throw new ArgumentException($"Name the behaviour and its field, such as Door.Open, instead of '{check.Member}'.");
                    var value = $"Get<{check.Member[..dot]}>(Find({Quote(check.Node)})).{check.Member[(dot + 1)..]}";
                    Line(2, check.Value switch
                    {
                        "true" => $"Assert.True({value});",
                        "false" => $"Assert.False({value});",
                        var number when double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) =>
                            FormattableString.Invariant($"Assert.Near({parsed:R}, {value});"),
                        var other => $"Assert.Equal({Quote(other)}, {value}?.ToString());",
                    });
                    break;
            }
        Line(1, "}");
        Line(0, "}");
        return text.ToString();
    }

    /// <summary>Reads a check such as <c>Level/Ball=1,0.5,-2</c>.</summary>
    public static SessionCheck ParsePosition(string text, SessionCheckKind kind, float tolerance)
    {
        var equals = text.LastIndexOf('=');
        var numbers = equals < 0 ? [] : text[(equals + 1)..].Split(',').Select(part => float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value) ? value : (float?)null).ToArray();
        return equals > 0 && numbers is [{ } x, { } y, { } z] ? new(kind, text[..equals].Trim(), new(x, y, z), tolerance)
            : throw new ArgumentException($"Write a position as Node=x,y,z instead of '{text}'.");
    }

    /// <summary>Reads a check such as <c>Level/Door:Door.Open=true</c>.</summary>
    public static SessionCheck ParseValue(string text) => ValueCheck().Match(text) is { Success: true } match
        ? new(SessionCheckKind.Value, match.Groups[1].Value.Trim(), Member: match.Groups[2].Value, Value: match.Groups[3].Value)
        : throw new ArgumentException($"Write a value as Node:Behaviour.Field=value instead of '{text}'.");

    [GeneratedRegex(@"^(.+):([\w.]+\.\w+)=(.*)$")]
    private static partial Regex ValueCheck();

    private static string Quote(string text) => JsonSerializer.Serialize(text, Literal);
    private static readonly JsonSerializerOptions Literal = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture) + "f";
    private static string Point(Vector3 point) => $"new({Number(point.X)}, {Number(point.Y)}, {Number(point.Z)})";
}
