using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Vultured;

public enum ShaderParameterType { Float, Vector2, Vector3, Vector4, Color, Texture }

public readonly record struct ShaderParameter(string Name, ShaderParameterType Type);

/// <summary>Named values shared by the stages of a custom shader. Set values on the rendering thread.</summary>
public sealed class ShaderParameters
{
    public const int MaxTextures = 4;
    internal readonly record struct Field(ShaderParameter Parameter, int Offset, int Size, int Binding);

    private readonly Dictionary<string, Field> _fields = new(StringComparer.Ordinal);
    internal byte[] Data { get; }
    internal Texture?[] Textures { get; } = new Texture?[MaxTextures];
    internal int UniformRevision { get; private set; }
    internal int TextureRevision { get; private set; }
    public IReadOnlyList<ShaderParameter> Definitions { get; }

    internal ShaderParameters(ReadOnlySpan<ShaderParameter> definitions)
    {
        Definitions = Array.AsReadOnly(definitions.ToArray());
        var offset = 0;
        var texture = 0;
        foreach (var parameter in definitions)
        {
            if (parameter.Name is null || parameter.Name.StartsWith("gl_", StringComparison.Ordinal)
                || parameter.Name.Contains("__", StringComparison.Ordinal)
                || !Regex.IsMatch(parameter.Name, @"\A[A-Za-z_][A-Za-z0-9_]*\z"))
                throw new ArgumentException($"Invalid GLSL parameter name '{parameter.Name}'.", nameof(definitions));

            var (size, alignment) = parameter.Type switch
            {
                ShaderParameterType.Float => (4, 4),
                ShaderParameterType.Vector2 => (8, 8),
                ShaderParameterType.Vector3 => (12, 16),
                ShaderParameterType.Vector4 or ShaderParameterType.Color => (16, 16),
                ShaderParameterType.Texture => (0, 1),
                _ => throw new ArgumentOutOfRangeException(nameof(definitions)),
            };
            offset = Align(offset, alignment);
            var binding = parameter.Type == ShaderParameterType.Texture ? ++texture : 0;
            if (texture > MaxTextures)
                throw new ArgumentException($"A custom shader supports up to {MaxTextures} extra textures.", nameof(definitions));
            if (!_fields.TryAdd(parameter.Name, new Field(parameter, offset, size, binding)))
                throw new ArgumentException($"Duplicate shader parameter '{parameter.Name}'.", nameof(definitions));
            offset += size;
        }
        var bytes = Math.Max(16, Align(offset, 16));
        if (bytes > 16 * 1024)
            throw new ArgumentException("Custom shader parameters exceed the 16 KiB uniform limit.", nameof(definitions));
        Data = new byte[bytes];
    }

    private static int Align(int value, int alignment) => (value + alignment - 1) & -alignment;

    private Field GetField(string name, ShaderParameterType type)
    {
        if (!_fields.TryGetValue(name, out var field) || field.Parameter.Type != type)
            throw new ArgumentException($"No {type} parameter named '{name}'.", nameof(name));
        return field;
    }

    private void Set<T>(string name, ShaderParameterType type, T value) where T : unmanaged
    {
        var field = GetField(name, type);
        MemoryMarshal.Write(Data.AsSpan(field.Offset, field.Size), in value);
        UniformRevision++;
    }

    private T Get<T>(string name, ShaderParameterType type) where T : unmanaged
    {
        var field = GetField(name, type);
        return MemoryMarshal.Read<T>(Data.AsSpan(field.Offset, field.Size));
    }

    public void SetFloat(string name, float value) => Set(name, ShaderParameterType.Float, value);
    public void SetVector(string name, Vector2 value) => Set(name, ShaderParameterType.Vector2, value);
    public void SetVector(string name, Vector3 value) => Set(name, ShaderParameterType.Vector3, value);
    public void SetVector(string name, Vector4 value) => Set(name, ShaderParameterType.Vector4, value);
    public void SetColor(string name, Vector4 value) => Set(name, ShaderParameterType.Color, value);
    public void SetTexture(string name, Texture? value)
    {
        var index = GetField(name, ShaderParameterType.Texture).Binding - 1;
        if (ReferenceEquals(Textures[index], value)) return;
        Textures[index] = value;
        TextureRevision++;
    }

    public float GetFloat(string name) => Get<float>(name, ShaderParameterType.Float);
    public Vector2 GetVector2(string name) => Get<Vector2>(name, ShaderParameterType.Vector2);
    public Vector3 GetVector3(string name) => Get<Vector3>(name, ShaderParameterType.Vector3);
    public Vector4 GetVector4(string name) => Get<Vector4>(name, ShaderParameterType.Vector4);
    public Vector4 GetColor(string name) => Get<Vector4>(name, ShaderParameterType.Color);
    public Texture? GetTexture(string name) => Textures[GetField(name, ShaderParameterType.Texture).Binding - 1];

    internal string Declarations()
    {
        var glsl = new StringBuilder("layout(std140, set = 2, binding = 0) uniform ShaderParameters {\n");
        if (_fields.Values.All(field => field.Binding != 0))
            glsl.AppendLine("    float _vulturedUnused;");
        foreach (var parameter in Definitions)
        {
            var field = _fields[parameter.Name];
            var type = parameter.Type switch
            {
                ShaderParameterType.Float => "float",
                ShaderParameterType.Vector2 => "vec2",
                ShaderParameterType.Vector3 => "vec3",
                ShaderParameterType.Vector4 or ShaderParameterType.Color => "vec4",
                _ => null,
            };
            if (type is not null) glsl.AppendLine($"    layout(offset = {field.Offset}) {type} {parameter.Name};");
        }
        glsl.AppendLine("} parameters;");
        foreach (var parameter in Definitions)
        {
            var field = _fields[parameter.Name];
            if (field.Binding != 0)
                glsl.AppendLine($"layout(set = 2, binding = {field.Binding}) uniform sampler2D {parameter.Name};");
        }
        return glsl.ToString();
    }
}
