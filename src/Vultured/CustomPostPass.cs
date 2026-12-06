using Silk.NET.Vulkan;

namespace Vultured;

public enum CustomPostStage { BeforeToneMapping, AfterToneMapping }

/// <summary>A fullscreen GLSL effect. Add it to the scene's ordered <see cref="SceneRendering.CustomPostProcessing"/> list.</summary>
public sealed class CustomPostPass : IDisposable
{
    private readonly WatchedShader<Pipeline[]> _shader;
    private readonly ShaderParameterBindings _bindings;
    private readonly Action<CustomPostPass> _remove;
    private bool _disposed;

    public bool Enabled { get; set; } = true;
    public CustomPostStage Stage { get; set; } = CustomPostStage.AfterToneMapping;
    public ShaderParameters Parameters => _bindings.Parameters;
    public string ShaderPath => _shader.Path;
    public int ShaderVersion => _shader.Version;
    public string? ShaderError => _shader.Error;

    internal CustomPostPass(WatchedShader<Pipeline[]> shader, ShaderParameterBindings bindings, Action<CustomPostPass> remove)
    {
        _shader = shader;
        _bindings = bindings;
        _remove = remove;
    }

    internal Pipeline Pipeline(bool hdr) => _shader.Current[hdr ? 0 : 1];
    internal DescriptorSet ParameterSet(int frame) => _bindings.Set(frame);

    internal void Prepare(int frame)
    {
        _shader.Poll();
        _bindings.Prepare(frame);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _remove(this);
        _shader.Dispose();
        _bindings.Dispose();
    }
}
