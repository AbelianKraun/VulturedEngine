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

    public string Compile()
    {
        if (Nodes.Length > 64) throw new ArgumentException("A surface graph supports up to 64 nodes.");
        var shader = new StringBuilder("void surface(inout SurfaceInput i, inout SurfaceOutput o) {\n");
        for (var index = 0; index < Nodes.Length; index++)
        {
            var n = Nodes[index];
            string Input(int source) => source >= 0 && source < index
                ? $"n{source}" : throw new ArgumentException($"Node {index + 1} needs an earlier node as input.");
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

        int Output(int index) => index < Nodes.Length ? index : throw new ArgumentException("Select an existing output node.");
        static string Number(float value) => float.IsFinite(value) ? value.ToString("0.0########", CultureInfo.InvariantCulture)
            : throw new ArgumentException("Surface graph values must be finite.");
    }
}
