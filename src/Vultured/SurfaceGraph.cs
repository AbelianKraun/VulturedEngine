using System.Globalization;
using System.Numerics;
using System.Text;

namespace Vultured;

public enum SurfaceOperator { Constant, Texture, Checker, Multiply, Blend }

public sealed record SurfaceGraphNode(SurfaceOperator Operation, Vector3 Value, int A = -1, int B = -1, float Factor = 0.5f);

/// <summary>Nodes read earlier outputs. The selected outputs multiply the base material color or replace its roughness.</summary>
public sealed record SurfaceGraph(SurfaceGraphNode[] Nodes, int Color = -1, int Roughness = -1)
{
#if !VULTURED_BROWSER
    internal string SourcePath()
    {
        var source = Compile();
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        var directory = Path.Combine(Path.GetTempPath(), "Vultured", "SurfaceGraphs");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, key + ".glsl");
        if (File.Exists(path) && File.ReadAllText(path) == source) return path;
        var pending = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(pending, source);
            File.Move(pending, path, overwrite: true);
        }
        finally { File.Delete(pending); }
        return path;
    }
#endif

    /// <summary>The most nodes a graph may have; the web mesh shader holds as many node outputs.</summary>
    internal const int MaxNodes = 64;

    public string Compile()
    {
        CheckSize();
        var shader = new StringBuilder("void surface(inout SurfaceInput i, inout SurfaceOutput o) {\n");
        for (var index = 0; index < Nodes.Length; index++)
        {
            var n = Nodes[index];
            string Input(int source) => $"n{EarlierInput(source, index)}";
            var expression = n.Operation switch
            {
                SurfaceOperator.Constant => $"vec3({Number(n.Value.X)}, {Number(n.Value.Y)}, {Number(n.Value.Z)})",
                SurfaceOperator.Texture => "texture(albedoTexture, i.uv).rgb",
                SurfaceOperator.Checker => $"vec3(mod(dot(floor(i.uv * {Number(n.Factor)}), vec2(1.0)), 2.0))",
                SurfaceOperator.Multiply => $"{Input(n.A)} * {Input(n.B)}",
                SurfaceOperator.Blend => $"mix({Input(n.A)}, {Input(n.B)}, {Number(n.Factor)})",
                _ => throw new ArgumentOutOfRangeException(nameof(Nodes)),
            };
            shader.AppendLine($"    vec3 n{index} = {expression};");
        }
        if (Color >= 0) shader.AppendLine($"    o.albedo = n{Output(Color)} * object.baseColor.rgb;");
        if (Roughness >= 0) shader.AppendLine($"    o.roughness = clamp(n{Output(Roughness)}.r, 0.0, 1.0);");
        return shader.AppendLine("}").ToString();

        static string Number(float value) => Finite(value).ToString("0.0########", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The graph as rows of the web player's node table, with the checks of <see cref="Compile"/>: a header
    /// (node count, colour output, roughness output, each -1 for none; then zero), then per node its value and factor,
    /// and its operator and inputs. The web mesh shader evaluates the rows in order, as the desktop shader does.
    /// </summary>
    internal Vector4[] Pack()
    {
        CheckSize();
        var rows = new Vector4[2 + 2 * Nodes.Length];
        rows[0] = new(Nodes.Length, Color >= 0 ? Output(Color) : -1, Roughness >= 0 ? Output(Roughness) : -1, 0);
        for (var index = 0; index < Nodes.Length; index++)
        {
            var n = Nodes[index];
            var (a, b) = n.Operation is SurfaceOperator.Multiply or SurfaceOperator.Blend
                ? (EarlierInput(n.A, index), EarlierInput(n.B, index)) : (0, 0);
            if (n.Operation is < SurfaceOperator.Constant or > SurfaceOperator.Blend) throw new ArgumentOutOfRangeException(nameof(Nodes));
            var value = n.Operation == SurfaceOperator.Constant ? new Vector3(Finite(n.Value.X), Finite(n.Value.Y), Finite(n.Value.Z)) : default;
            var factor = n.Operation is SurfaceOperator.Checker or SurfaceOperator.Blend ? Finite(n.Factor) : 0;
            rows[2 + 2 * index] = new(value, factor);
            rows[3 + 2 * index] = new((float)n.Operation, a, b, 0);
        }
        return rows;
    }

    private void CheckSize()
    {
        if (Nodes.Length > MaxNodes) throw new ArgumentException($"A surface graph supports up to {MaxNodes} nodes.");
    }

    private static int EarlierInput(int source, int index) => source >= 0 && source < index
        ? source : throw new ArgumentException($"Node {index + 1} needs an earlier node as input.");

    private int Output(int index) => index < Nodes.Length ? index : throw new ArgumentException("Select an existing output node.");

    private static float Finite(float value) => float.IsFinite(value) ? value : throw new ArgumentException("Surface graph values must be finite.");
}
