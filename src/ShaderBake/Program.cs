using System.Text;
using Silk.NET.Shaderc;

// Compiles Shaders/*.vert|*.frag|*.comp|*.tesc|*.tese to SPIR-V. Usage: ShaderBake <shaderDir> <outputDir>
// A shader is skipped when its .spv is newer than the shader, every file it includes and this tool.
// #include expansion mirrors Vultured.ShaderCompiler so baked and runtime-compiled output agree.
return Baker.Run(args);

internal static unsafe class Baker
{
    private const string IncludeDirective = "#include \"";

    public static int Run(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("usage: ShaderBake <shaderDir> <outputDir>");
            return 2;
        }
        var (shaderDir, outputDir) = (Path.GetFullPath(args[0]), Path.GetFullPath(args[1]));
        Directory.CreateDirectory(outputDir);

        var toolTime = File.GetLastWriteTimeUtc(typeof(Baker).Assembly.Location);
        var sources = Directory.EnumerateFiles(shaderDir)
            .Where(f => KindOf(f) is not null)
            .ToDictionary(f => Path.GetFileName(f), f => f);

        foreach (var stale in Directory.EnumerateFiles(outputDir, "*.spv"))
            if (!sources.ContainsKey(Path.GetFileNameWithoutExtension(stale))) File.Delete(stale);

        Shaderc? shaderc = null; // Never disposed, see Vultured.ShaderCompiler.
        var failed = false;
        var compiled = 0;
        foreach (var (name, path) in sources)
        {
            var output = Path.Combine(outputDir, name + ".spv");
            var includes = new List<string>();
            string text;
            try { text = Expand(File.ReadAllText(path), shaderDir, includes); }
            catch (Exception e)
            {
                Console.Error.WriteLine($"{path}: error SHADER: {e.Message}");
                failed = true;
                continue;
            }

            var newestInput = new[] { toolTime, File.GetLastWriteTimeUtc(path) }
                .Concat(includes.Select(File.GetLastWriteTimeUtc)).Max();
            if (File.Exists(output) && File.GetLastWriteTimeUtc(output) >= newestInput) continue;

            shaderc ??= Shaderc.GetApi();
            var bytes = Compile(shaderc, text, name, KindOf(path)!.Value, out var error);
            if (bytes is null)
            {
                Console.Error.WriteLine($"{path}: error SHADER: {error}");
                failed = true;
                continue;
            }
            File.WriteAllBytes(output, bytes);
            compiled++;
        }
        Console.WriteLine($"ShaderBake: {compiled} compiled, {sources.Count - compiled} up to date.");
        return failed ? 1 : 0;
    }

    private static ShaderKind? KindOf(string path) => Path.GetExtension(path) switch
    {
        ".vert" => ShaderKind.VertexShader,
        ".frag" => ShaderKind.FragmentShader,
        ".comp" => ShaderKind.ComputeShader,
    ".tesc" => ShaderKind.TessControlShader,
    ".tese" => ShaderKind.TessEvaluationShader,
        _ => null,
    };

    private static string Expand(string source, string shaderDir, List<string> includes)
    {
        var expanded = new StringBuilder();
        foreach (var line in source.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith(IncludeDirective, StringComparison.Ordinal))
            {
                var path = Path.Combine(shaderDir, trimmed[IncludeDirective.Length..].TrimEnd('"'));
                includes.Add(path);
                expanded.Append(Expand(File.ReadAllText(path), shaderDir, includes)).Append('\n');
            }
            else
                expanded.Append(line).Append('\n');
        }
        return expanded.ToString();
    }

    private static byte[]? Compile(Shaderc shaderc, string text, string name, ShaderKind kind, out string? error)
    {
        var source = Encoding.UTF8.GetBytes(text);
        var compiler = shaderc.CompilerInitialize();
        CompilationResult* result;
        fixed (byte* pSource = source)
            result = shaderc.CompileIntoSpv(compiler, pSource, (nuint)source.Length, kind, name, "main", null);
        try
        {
            if (shaderc.ResultGetCompilationStatus(result) != CompilationStatus.Success)
            {
                error = shaderc.ResultGetErrorMessageS(result);
                return null;
            }
            error = null;
            return new ReadOnlySpan<byte>(shaderc.ResultGetBytes(result), (int)shaderc.ResultGetLength(result)).ToArray();
        }
        finally
        {
            shaderc.ResultRelease(result);
            shaderc.CompilerRelease(compiler);
        }
    }
}
