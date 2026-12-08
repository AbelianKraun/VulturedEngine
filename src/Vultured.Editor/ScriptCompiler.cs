using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Vultured.Editor;

internal sealed record ScriptArtifact(byte[]? Assembly, string Diagnostics);

internal sealed partial class ScriptSources(Workspace project)
{
    public const string AssemblyName = ScriptProject.AssemblyName;

    public string[] List() => Directory.EnumerateFiles(project.Scripts, "*.cs", Recursive)
        .Select(path => Path.GetRelativePath(project.Scripts, path).Replace('\\', '/'))
        .Order(StringComparer.Ordinal).ToArray();

    /// <summary>Every folder under Scripts/, relative to it, with '/' separators.</summary>
    public string[] ListFolders() => Directory.EnumerateDirectories(project.Scripts, "*", Recursive)
        .Select(path => Path.GetRelativePath(project.Scripts, path).Replace('\\', '/'))
        .Order(StringComparer.Ordinal).ToArray();

    public string NewFolder(string folder, string name)
    {
        Workspace.CheckName(name);
        var relative = ProjectAssets.InFolder(folder, name);
        Directory.CreateDirectory(Path.Combine(project.Scripts, relative));
        return relative;
    }

    /// <summary>Writes a Behaviour template to <c>Scripts/&lt;folder&gt;/&lt;name&gt;.cs</c>; the class is named like the file.</summary>
    public object Create(string name, string folder = "")
    {
        if (!ClassName().IsMatch(name) || ReservedTypes.Contains(name))
            throw new ArgumentException("Use a PascalCase C# type name such as Rotate or PlayerMovement.");
        var file = ProjectAssets.InFolder(folder, name + ".cs");
        var source = $$"""
            using System.Numerics;
            using Vultured;

            namespace Scripts;

            public sealed class {{name}} : Behaviour
            {
                public override void Update(Vultured.Time time)
                {
                    var step = Quaternion.CreateFromAxisAngle(Vector3.UnitY, time.Delta);
                    Node.Transform.Rotation = Quaternion.Normalize(Node.Transform.Rotation * step);
                }
            }
            """;
        Write(file, source, overwrite: false);
        return new { file, type = $"Scripts.{name}" };
    }

    /// <summary>The compiled behaviour <paramref name="file"/> defines: the type named like the file, as in Unity.</summary>
    public static string? BehaviourType(string file, IEnumerable<string> types)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        return types.FirstOrDefault(type => type == name || type.EndsWith("." + name, StringComparison.Ordinal));
    }

    /// <summary>Attaches the behaviour <paramref name="file"/> defines to <paramref name="nodes"/> and returns its type.</summary>
    public static string Attach(Scene scene, IReadOnlyList<Node> nodes, string file, IEnumerable<string> types)
    {
        if (nodes.Count == 0) throw new InvalidOperationException("Select a node to attach the behaviour to.");
        var type = BehaviourType(file, types) ?? throw new InvalidOperationException(
            $"No compiled behaviour is named {Path.GetFileNameWithoutExtension(file)}. Name the class like the file, then compile.");
        foreach (var node in nodes) SceneEditing.Bind(scene, node.Id, type, true);
        return type;
    }

    public string Read(string file) => Workspace.Read(SourcePath(file));

    public string Write(string file, string source, bool overwrite, string? expectedRevision = null)
    {
        using var locked = project.Lock();
        var path = SourcePath(file);
        if (expectedRevision is not null && (!File.Exists(path) || Workspace.Revision(Workspace.Read(path)) != expectedRevision))
            throw new InvalidOperationException($"Script '{file}' changed on disk. Read it again before writing.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Workspace.Write(path, source, overwrite);
        return Workspace.Revision(source);
    }

    public async Task<ScriptArtifact> Compile(CancellationToken cancellationToken, string configuration = ScriptProject.DefaultConfiguration,
        string? originalSources = null)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (project.Lock())
            foreach (var file in List()) files.Add(file, File.ReadAllBytes(Path.Combine(project.Scripts, file)));
        if (files.Count == 0) return new(null, "No C# sources.");

        var directory = Directory.CreateTempSubdirectory("vultured-scripts-").FullName;
        try
        {
            foreach (var (file, source) in files)
            {
                var path = Path.Combine(directory, "Sources", file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, source);
            }

            var csproj = Path.Combine(directory, AssemblyName + ".csproj");
            var snapshot = Path.Combine(directory, "Sources");
            var pathMap = ScriptProject.Escape(snapshot) + "=" + ScriptProject.Escape(originalSources ?? project.Scripts);
            ScriptProject.Create("Sources", pathMap: pathMap).Save(csproj);

            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
            foreach (var argument in new[] { "build", csproj, "--nologo", "-v:q", "-c", configuration, "--disable-build-servers",
                         "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false",
                         "-p:ImportDirectoryPackagesProps=false", "-p:NuGetAudit=false",
                         "-p:GenerateFullPaths=true", "-p:RestoreSources=" + directory })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the .NET SDK.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(cancellationToken); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                await Task.WhenAll(stdout, stderr);
                throw;
            }
            var diagnostics = ((await stdout) + (await stderr)).Trim()
                .Replace(Path.Combine(directory, "Sources"), project.Scripts)
                .Replace(csproj, AssemblyName);
            if (process.ExitCode != 0) throw new InvalidOperationException(diagnostics);
            var dll = Path.Combine(directory, "bin", configuration, ScriptProject.Framework, AssemblyName + ".dll");
            return new(await File.ReadAllBytesAsync(dll, cancellationToken), diagnostics);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private string SourcePath(string file)
    {
        if (string.IsNullOrWhiteSpace(file) || !file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .cs path relative to Scripts/.");
        var segments = file.Replace('\\', '/').Split('/');
        foreach (var segment in segments[..^1]) Workspace.CheckName(segment);
        Workspace.CheckName(Path.GetFileNameWithoutExtension(segments[^1]));
        var path = project.Scripts;
        foreach (var segment in segments)
        {
            path = Path.Combine(path, segment);
            if ((File.Exists(path) || Directory.Exists(path))
                && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Script paths cannot use symbolic links.");
        }
        return path;
    }

    internal static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        MatchCasing = MatchCasing.PlatformDefault,
    };

    [GeneratedRegex(@"\A[A-Z][A-Za-z0-9_]{0,63}\z")]
    private static partial Regex ClassName();

    private static readonly HashSet<string> ReservedTypes = ["Behaviour", "Vultured", "App", "AppServices", "Scripts"];
}
