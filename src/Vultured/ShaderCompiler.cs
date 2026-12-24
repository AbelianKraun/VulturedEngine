using System.Text;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;

namespace Vultured;

internal static unsafe class ShaderCompiler
{
    private const string IncludeDirective = "#include \"";

    /// <summary>
    /// Compiles a GLSL shader embedded in this assembly. Lines of the form
    /// <c>#include "file.glsl"</c> are replaced with that embedded file's text, which can include others.
    /// </summary>
    public static ShaderModule CompileEmbedded(GraphicsDevice gd, string resourceName, ShaderKind kind)
    {
        // Build-time output (see ShaderBake) wins; shaders it did not pick up compile here.
        var baked = typeof(ShaderCompiler).Assembly.GetManifestResourceStream(resourceName + ".spv");
        if (baked is not null)
        {
            using (baked)
            {
                var spirv = new byte[baked.Length];
                baked.ReadExactly(spirv);
                return CreateModule(gd, spirv, resourceName);
            }
        }

        return CreateModule(gd, CompileSource(ExpandIncludes(ReadResource(resourceName)), kind, resourceName), resourceName);
    }

    // Loaded on first use and never disposed: disposing unloads the library, whose per-thread destructors then crash the
    // process on Linux when a thread that compiled a shader exits.
    private static readonly Lazy<Shaderc> s_shaderc = new(Shaderc.GetApi);

    internal static byte[] CompileSource(string glsl, ShaderKind kind, string resourceName, string? userPath = null)
    {
        var key = ShaderCache.Key(glsl, kind);
        if (ShaderCache.Find(key) is { } cached) return cached;
        var spirv = Compile(glsl, kind, resourceName, userPath);
        ShaderCache.Store(key, spirv);
        return spirv;
    }

    private static byte[] Compile(string glsl, ShaderKind kind, string resourceName, string? userPath)
    {
        var source = Encoding.UTF8.GetBytes(glsl);
        Shaderc shaderc;
        try { shaderc = s_shaderc.Value; }
        catch (Exception error) when (error is FileNotFoundException or DllNotFoundException)
        {
            throw new VulkanException($"Shader '{resourceName}' was not compiled when the game was exported, and the export left the shader compiler out. Export the game again.");
        }
        var compiler = shaderc.CompilerInitialize();
        CompilationResult* result;
        fixed (byte* pSource = source)
            result = shaderc.CompileIntoSpv(compiler, pSource, (nuint)source.Length, kind, resourceName, "main", null);
        try
        {
            if (shaderc.ResultGetCompilationStatus(result) != CompilationStatus.Success)
            {
                var diagnostics = shaderc.ResultGetErrorMessageS(result);
                if (userPath is not null) diagnostics = CustomShaderTemplate.MapDiagnostics(diagnostics, userPath);
                throw new VulkanException($"Shader '{resourceName}': {diagnostics}");
            }

            return new ReadOnlySpan<byte>(shaderc.ResultGetBytes(result), (int)shaderc.ResultGetLength(result)).ToArray();
        }
        finally
        {
            shaderc.ResultRelease(result);
            shaderc.CompilerRelease(compiler);
        }
    }

    internal static ShaderModule CreateModule(GraphicsDevice gd, ReadOnlySpan<byte> spirv, string name)
    {
        fixed (byte* code = spirv)
        {
            var createInfo = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)spirv.Length,
                PCode = (uint*)code,
            };
            gd.Vk.CreateShaderModule(gd.Device, in createInfo, null, out var module)
                .ThrowOnError("vkCreateShaderModule");
            gd.SetName(module, name);
            return module;
        }
    }

    internal static string ExpandIncludes(string source)
    {
        var expanded = new StringBuilder();
        foreach (var line in source.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith(IncludeDirective, StringComparison.Ordinal))
                expanded.Append(ExpandIncludes(ReadResource(trimmed[IncludeDirective.Length..].TrimEnd('"')))).Append('\n');
            else
                expanded.Append(line).Append('\n');
        }
        return expanded.ToString();
    }

    internal static string ReadResource(string resourceName)
    {
        using var stream = typeof(ShaderCompiler).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new VulkanException($"Shader resource '{resourceName}' not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
