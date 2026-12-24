using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Vultured;

public enum ShaderParameterType { Float, Vector2, Vector3, Vector4, Color, Texture, Toggle }

/// <summary>A value a custom shader reads by name.</summary>
public readonly record struct ShaderParameter(string Name, ShaderParameterType Type)
{
    /// <summary>What the shader reads until a material or a script sets it.</summary>
    public Vector4 Default { get; init; }
    /// <summary>The ends of the inspector's slider for a float; both null for none. A script can go past them.</summary>
    public float? Minimum { get; init; }
    public float? Maximum { get; init; }

    internal ShaderValue DefaultValue => Type == ShaderParameterType.Texture ? ShaderValue.FromTexture(null) : ShaderValue.Of(Type, Default);
}

/// <summary>Where each parameter of a shader is in its uniform block (std140, as WGSL lays it out too) and texture slots.</summary>
internal sealed class ShaderLayout
{
    internal readonly record struct Field(ShaderParameter Parameter, int Offset, int Size, int Binding);

    private readonly Dictionary<string, Field> _fields = new(StringComparer.Ordinal);
    public IReadOnlyList<ShaderParameter> Definitions { get; }
    public int Bytes { get; }

    public ShaderLayout(ReadOnlySpan<ShaderParameter> definitions)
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
                ShaderParameterType.Float or ShaderParameterType.Toggle => (4, 4),
                ShaderParameterType.Vector2 => (8, 8),
                ShaderParameterType.Vector3 => (12, 16),
                ShaderParameterType.Vector4 or ShaderParameterType.Color => (16, 16),
                ShaderParameterType.Texture => (0, 1),
                _ => throw new ArgumentOutOfRangeException(nameof(definitions)),
            };
            offset = Align(offset, alignment);
            var binding = parameter.Type == ShaderParameterType.Texture ? ++texture : 0;
            if (texture > ShaderParameters.MaxTextures)
                throw new ArgumentException($"A custom shader supports up to {ShaderParameters.MaxTextures} extra textures.", nameof(definitions));
            if (!_fields.TryAdd(parameter.Name, new Field(parameter, offset, size, binding)))
                throw new ArgumentException($"Duplicate shader parameter '{parameter.Name}'.", nameof(definitions));
            offset += size;
        }
        Bytes = Math.Max(16, Align(offset, 16));
        if (Bytes > 16 * 1024)
            throw new ArgumentException("Custom shader parameters exceed the 16 KiB uniform limit.", nameof(definitions));
    }

    private static int Align(int value, int alignment) => (value + alignment - 1) & -alignment;

    internal static int Components(ShaderParameterType type) => type switch
    {
        ShaderParameterType.Vector2 => 2,
        ShaderParameterType.Vector3 => 3,
        ShaderParameterType.Vector4 or ShaderParameterType.Color => 4,
        ShaderParameterType.Texture => 0,
        _ => 1,
    };

    public Field? Find(string name) => _fields.TryGetValue(name, out var field) ? field : null;

    /// <summary>The GLSL declarations the parameters stand for.</summary>
    public string Declarations()
    {
        var glsl = new StringBuilder("layout(std140, set = 2, binding = 0) uniform ShaderParameters {\n");
        if (_fields.Values.All(field => field.Binding != 0))
            glsl.Append("    float _vulturedUnused;\n");
        foreach (var parameter in Definitions)
        {
            var field = _fields[parameter.Name];
            var type = parameter.Type switch
            {
                ShaderParameterType.Float => "float",
                ShaderParameterType.Toggle => "bool",
                ShaderParameterType.Vector2 => "vec2",
                ShaderParameterType.Vector3 => "vec3",
                ShaderParameterType.Vector4 or ShaderParameterType.Color => "vec4",
                _ => null,
            };
            if (type is not null) glsl.Append($"    layout(offset = {field.Offset}) {type} {parameter.Name};\n");
        }
        glsl.Append("} parameters;\n");
        foreach (var parameter in Definitions)
        {
            var field = _fields[parameter.Name];
            if (field.Binding != 0)
                glsl.Append($"layout(set = 2, binding = {field.Binding}) uniform sampler2D {parameter.Name};\n");
        }
        return glsl.ToString();
    }

    /// <summary>
    /// The WGSL declarations of the browser player: the uniform block at <paramref name="firstBinding"/>, then each texture
    /// with its sampler, named <paramref name="prefix"/>, its name and <c>Sampler</c>. A toggle is a u32.
    /// </summary>
    public string WebDeclarations(int firstBinding, string prefix)
    {
        var wgsl = new StringBuilder("struct ShaderParameters {\n");
        if (_fields.Values.All(field => field.Binding != 0)) wgsl.Append("    vultured_unused: vec4f,\n");
        foreach (var parameter in Definitions)
            if (parameter.Type != ShaderParameterType.Texture)
                wgsl.Append($"    {parameter.Name}: {parameter.Type switch
                {
                    ShaderParameterType.Float => "f32",
                    ShaderParameterType.Toggle => "u32",
                    ShaderParameterType.Vector2 => "vec2f",
                    ShaderParameterType.Vector3 => "vec3f",
                    _ => "vec4f",
                }},\n");
        wgsl.Append($"}};\n@group(1) @binding({firstBinding}) var<uniform> parameters: ShaderParameters;\n");
        foreach (var parameter in Definitions)
            if (_fields[parameter.Name].Binding is > 0 and var slot)
                wgsl.Append($"@group(1) @binding({firstBinding + slot}) var {prefix}{parameter.Name}: texture_2d<f32>;\n")
                    .Append($"@group(1) @binding({firstBinding + ShaderParameters.MaxTextures + slot}) var {prefix}{parameter.Name}Sampler: sampler;\n");
        return wgsl.ToString();
    }
}

/// <summary>
/// Named values shared by the stages of a custom shader. Those of a material instance follow its parent's in every
/// parameter the instance has not set. Set values on the rendering thread.
/// </summary>
public sealed class ShaderParameters
{
    public const int MaxTextures = 4;

    private readonly ShaderParameters? _parent;
    private readonly Dictionary<string, ShaderValue> _own = new(StringComparer.Ordinal);
    private readonly HashSet<string>? _warned;
    private readonly Texture?[] _textures = new Texture?[MaxTextures];
    private byte[] _data = [];
    private ShaderLayout _layout;
    private int _revision;
    private long _packed = -1;

    internal ShaderParameters(ReadOnlySpan<ShaderParameter> definitions) : this(new ShaderLayout(definitions)) { }

    /// <param name="editable">
    /// The declarations come from a file that can change while the game runs: a name it does not have logs a warning instead of throwing.
    /// </param>
    internal ShaderParameters(ShaderLayout layout, bool editable = false)
    {
        _layout = layout;
        if (editable) _warned = new(StringComparer.Ordinal);
    }

    /// <summary>Values that follow <paramref name="parent"/> until they are set here.</summary>
    internal ShaderParameters(ShaderParameters parent)
    {
        _parent = parent;
        _layout = parent._layout;
    }

    internal ShaderParameters? Parent => _parent;
    internal ShaderLayout Layout => _parent?.Layout ?? _layout;
    public IReadOnlyList<ShaderParameter> Definitions => Layout.Definitions;

    /// <summary>Whether something is set here and not only in a parent.</summary>
    internal bool HasOwn => _own.Count > 0;
    /// <summary>The nearest of these values and their parents' that sets something, which draws the same.</summary>
    internal ShaderParameters Drawn => HasOwn || _parent is null ? this : _parent.Drawn;

    /// <summary>Grows with every change here or in a parent.</summary>
    internal long Version => _revision + (_parent?.Version ?? 0);

    /// <summary>The uniform block, packed again when a value here or in a parent changed.</summary>
    internal byte[] Data { get { Pack(); return _data; } }
    /// <summary>The texture of each slot; null draws white.</summary>
    internal Texture?[] Textures { get { Pack(); return _textures; } }

    private void Pack()
    {
        var (version, layout) = (Version, Layout);
        if (version == _packed) return;
        if (_data.Length != layout.Bytes) _data = new byte[layout.Bytes];
        Array.Clear(_data);
        Array.Clear(_textures);
        foreach (var parameter in layout.Definitions)
        {
            var field = layout.Find(parameter.Name)!.Value;
            var value = Find(parameter);
            if (field.Binding != 0) _textures[field.Binding - 1] = value.Texture;
            else if (parameter.Type == ShaderParameterType.Toggle) MemoryMarshal.Write(_data.AsSpan(field.Offset), value.Vector.X != 0 ? 1 : 0);
            else
            {
                var vector = value.Vector;
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref vector, 1))[..field.Size].CopyTo(_data.AsSpan(field.Offset));
            }
        }
        _packed = version;
    }

    /// <summary>The shader's file declares other parameters now. Values keep their names.</summary>
    internal void Relayout(ShaderLayout layout)
    {
        _layout = layout;
        _warned?.Clear();
        _revision++;
    }

    /// <summary>Takes what a file holds in place of everything set here. A value the shader does not declare waits for it to.</summary>
    internal void Apply(ShaderValues? values, Func<string, Texture?>? load)
    {
        if (_own.Count == 0 && values is not { Count: > 0 }) return;
        _own.Clear();
        foreach (var (name, value) in values ?? [])
            _own[name] = value is { Image: { Length: > 0 } image, Texture: null } ? ShaderValue.FromTexture(Load(name, image)) : value;
        _revision++;

        Texture? Load(string name, string image)
        {
            try { return load?.Invoke(image); }
            catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException)
            {
                Log.Warning($"Shader parameter '{name}' draws white: {error.Message}");
                return null;
            }
        }
    }

    private ShaderValue Find(in ShaderParameter parameter)
    {
        for (var at = this; at is not null; at = at._parent)
            if (at._own.TryGetValue(parameter.Name, out var value) && value.Fits(parameter.Type)) return value;
        return parameter.DefaultValue;
    }

    /// <summary>The parameter to set or read, or null after a warning when the file does not declare it.</summary>
    internal ShaderParameter? Check(string name, ShaderValue? value, ShaderParameterType? type = null)
    {
        var parameter = Layout.Find(name)?.Parameter;
        if (parameter is { } found && (type is null || found.Type == type) && (value is null || value.Value.Fits(found.Type))) return found;
        var expected = type ?? value?.Type;
        var message = $"No {(expected is null ? "" : expected + " ")}parameter named '{name}'.";
        var root = this;
        while (root._parent is not null) root = root._parent;
        if (root._warned is not { } warned) throw new ArgumentException(message, nameof(name));
        if (warned.Add(name)) Log.Warning($"{message} The shader declares {(Definitions.Count == 0 ? "none" : string.Join(", ", Definitions.Select(item => $"{item.Type} {item.Name}")))}.");
        return null;
    }

    /// <summary>
    /// Sets a parameter of any type. On the values of a material instance this overrides the parent's; <see cref="Reset"/> goes back.
    /// </summary>
    public void Set(string name, ShaderValue value)
    {
        if (Check(name, value) is not { } parameter) return;
        if (value.Type != ShaderParameterType.Texture) value = ShaderValue.Of(parameter.Type, value.Vector);
        else if (value.Image is not null) throw new ArgumentException("Load the image with App.LoadTexture and set the texture.", nameof(value));
        Store(name, value);
    }

    private void Set(string name, ShaderParameterType type, Vector4 value)
    {
        if (Check(name, null, type) is not null) Store(name, ShaderValue.Of(type, value));
    }

    private void Store(string name, ShaderValue value)
    {
        if (_own.TryGetValue(name, out var current) && current == value) return;
        _own[name] = value;
        _revision++;
    }

    /// <summary>Goes back to the parent's value, or to the shader's default without a parent.</summary>
    public void Reset(string name)
    {
        if (_own.Remove(name)) _revision++;
    }

    /// <summary>Resets every parameter.</summary>
    public void ResetAll()
    {
        if (_own.Count == 0) return;
        _own.Clear();
        _revision++;
    }

    /// <summary>The value the shader reads, whichever parent or default it comes from.</summary>
    public ShaderValue Get(string name) => Check(name, null) is { } parameter ? Find(parameter) : default;

    private Vector4 Get(string name, ShaderParameterType type) => Check(name, null, type) is { } parameter ? Find(parameter).Vector : default;

    public void SetFloat(string name, float value) => Set(name, ShaderParameterType.Float, new(value, 0, 0, 0));
    public void SetToggle(string name, bool value) => Set(name, ShaderParameterType.Toggle, value ? Vector4.UnitX : default);
    public void SetVector(string name, Vector2 value) => Set(name, ShaderParameterType.Vector2, new(value, 0, 0));
    public void SetVector(string name, Vector3 value) => Set(name, ShaderParameterType.Vector3, new(value, 0));
    public void SetVector(string name, Vector4 value) => Set(name, ShaderParameterType.Vector4, value);
    public void SetColor(string name, Vector4 value) => Set(name, ShaderParameterType.Color, value);
    /// <summary>Draws <paramref name="value"/> in a texture parameter; null draws white. The caller keeps the texture alive while it is drawn.</summary>
    public void SetTexture(string name, Texture? value)
    {
        if (Check(name, null, ShaderParameterType.Texture) is not null) Store(name, ShaderValue.FromTexture(value));
    }

    public float GetFloat(string name) => Get(name, ShaderParameterType.Float).X;
    public bool GetToggle(string name) => Get(name, ShaderParameterType.Toggle).X != 0;
    public Vector2 GetVector2(string name) => Get(name, ShaderParameterType.Vector2) is var value ? new(value.X, value.Y) : default;
    public Vector3 GetVector3(string name) => Get(name, ShaderParameterType.Vector3) is var value ? new(value.X, value.Y, value.Z) : default;
    public Vector4 GetVector4(string name) => Get(name, ShaderParameterType.Vector4);
    public Vector4 GetColor(string name) => Get(name, ShaderParameterType.Color);
    public Texture? GetTexture(string name) => Check(name, null, ShaderParameterType.Texture) is { } parameter ? Find(parameter).Texture : null;
}
