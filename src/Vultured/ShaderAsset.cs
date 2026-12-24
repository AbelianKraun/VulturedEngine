using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Vultured;

/// <summary>
/// A surface shader asset: a GLSL file with a <c>surface</c> function whose <c>#pragma</c> lines declare its parameters
/// and mode. The WGSL twin beside it, when there is one, draws it in the browser with the same parameters.
/// </summary>
/// <param name="Problems">What is wrong in the <c>#pragma</c> lines, as <c>file:line: error: text</c>.</param>
internal sealed partial record ShaderAsset(string Name, string Source, ShaderLayout Layout, bool Unlit, float BoundsPadding, string[] Problems)
{
    public const string Extension = ".shader.glsl", WebExtension = ".shader.wgsl";

    /// <summary>Whether the shader has a <c>vertexOffset</c> function.</summary>
    public bool MovesVertices { get; } = Declares(Source, @"vec3\s+vertexOffset");

    internal static bool Declares(string source, string function) => Regex.IsMatch(Comments().Replace(source, " "), $@"\b{function}\s*\(");

    public static bool Is(string key) => key.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);
    public static string WebTwin(string key) => key[..^Extension.Length] + WebExtension;

    /// <summary>Reads the declarations. A wrong one goes to <see cref="Problems"/> and the others stand.</summary>
    public static ShaderAsset Parse(string name, string source)
    {
        var parameters = new List<ShaderParameter>();
        var problems = new List<string>();
        var (unlit, padding, number) = (false, 0f, 0);
        foreach (var line in Comments().Replace(source, comment => new string('\n', comment.Value.Count(c => c == '\n'))).Split('\n'))
        {
            number++;
            if (Pragma().Match(line) is not { Success: true } pragma) continue;
            var text = pragma.Groups["text"].Value.Trim();
            try
            {
                switch (pragma.Groups["name"].Value)
                {
                    case "parameter":
                        var parameter = ParseParameter(text);
                        // Checks the name, duplicates and the limits with the parameters before it.
                        _ = new ShaderLayout([.. parameters, parameter]);
                        parameters.Add(parameter);
                        break;
                    case "unlit" when text.Length == 0: unlit = true; break;
                    case "bounds":
                        padding = Number(text);
                        if (padding < 0) throw new FormatException("The bounds padding cannot be negative.");
                        break;
                    case "optimize" or "debug" or "STDGL": break;
                    default: throw new FormatException($"Unknown #pragma '{line.Trim()["#pragma".Length..].Trim()}'. Use parameter, unlit or bounds.");
                }
            }
            catch (Exception error) when (error is FormatException or ArgumentException)
            {
                problems.Add($"{name}:{number}: error: {error.Message.Split(" (Parameter")[0]}");
            }
        }
        return new(name, source, new(parameters.ToArray()), unlit, padding, [.. problems]);
    }

    private static ShaderParameter ParseParameter(string text)
    {
        var match = Declaration().Match(text);
        if (!match.Success) throw new FormatException("Write a parameter as '#pragma parameter float name = 0.5 range(0, 1)'.");
        var type = match.Groups["type"].Value switch
        {
            "float" => ShaderParameterType.Float,
            "vec2" => ShaderParameterType.Vector2,
            "vec3" => ShaderParameterType.Vector3,
            "vec4" => ShaderParameterType.Vector4,
            "color" => ShaderParameterType.Color,
            "texture" => ShaderParameterType.Texture,
            "toggle" => ShaderParameterType.Toggle,
            var other => throw new FormatException($"Unknown parameter type '{other}'. Use float, vec2, vec3, vec4, color, texture or toggle."),
        };
        var parameter = new ShaderParameter(match.Groups["name"].Value, type);
        if (match.Groups["default"] is { Success: true, Value: var written }) parameter = parameter with { Default = ParseDefault(type, written.Trim()) };
        else if (type == ShaderParameterType.Color) parameter = parameter with { Default = Vector4.One };
        if (match.Groups["min"].Success)
        {
            if (type != ShaderParameterType.Float) throw new FormatException("Only a float has a range.");
            parameter = parameter with { Minimum = Number(match.Groups["min"].Value), Maximum = Number(match.Groups["max"].Value) };
            if (parameter.Minimum >= parameter.Maximum) throw new FormatException("A range goes from its lowest value to its highest.");
        }
        return parameter;
    }

    private static Vector4 ParseDefault(ShaderParameterType type, string text)
    {
        if (type == ShaderParameterType.Texture) throw new FormatException("A texture has no default; it is white until a material sets it.");
        if (type == ShaderParameterType.Toggle)
            return text switch { "true" => Vector4.UnitX, "false" => default, _ => throw new FormatException("A toggle is true or false.") };
        var parts = (text.StartsWith('(') && text.EndsWith(')') ? text[1..^1] : text).Split(',').Select(Number).ToArray();
        var count = ShaderLayout.Components(type);
        if (parts.Length != count && !(type == ShaderParameterType.Color && parts.Length == 3))
            throw new FormatException($"The default needs {count} number{(count == 1 ? "" : "s")}{(count == 1 ? "" : ", such as (" + string.Join(", ", Enumerable.Repeat("1", count)) + ")")}.");
        var value = type == ShaderParameterType.Color ? Vector4.UnitW : default;
        for (var i = 0; i < parts.Length; i++) value[i] = parts[i];
        return value;
    }

    private static float Number(string text) =>
        float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value)
            ? value : throw new FormatException($"'{text.Trim()}' is not a number.");

    [GeneratedRegex(@"/\*[\s\S]*?\*/|//[^\r\n]*")]
    internal static partial Regex Comments();

    [GeneratedRegex(@"^\s*#\s*pragma\s+(?<name>\w+)(?<text>.*)$")]
    private static partial Regex Pragma();

    [GeneratedRegex(@"^(?<type>\w+)\s+(?<name>\S+?)\s*(?:=\s*(?<default>\([^)]*\)|[^\s(]+)\s*)?(?:range\s*\((?<min>[^,)]+),(?<max>[^,)]+)\)\s*)?$")]
    private static partial Regex Declaration();
}
