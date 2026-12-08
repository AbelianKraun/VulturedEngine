using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Vultured.Editor;

internal sealed record ScriptArtifact(byte[]? Assembly, string Diagnostics);

internal sealed partial class ScriptSources(Workspace project)
{
    public const string AssemblyName = ScriptProject.AssemblyName;

    /// <summary>Every C# file under Scripts/ and Assets/, relative to the project, with '/' separators, e.g. <c>Assets/Enemies/Zombie.cs</c>.</summary>
    public string[] List() => Workspace.ScriptRoots
        .Select(root => Path.Combine(project.PathOnDisk, root)).Where(Directory.Exists)
        .SelectMany(root => Directory.EnumerateFiles(root, "*.cs", Recursive))
        .Select(path => Path.GetRelativePath(project.PathOnDisk, path).Replace('\\', '/'))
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

    /// <summary>
    /// Writes a Behaviour template to <c>&lt;folder&gt;/&lt;name&gt;.cs</c>, where <paramref name="folder"/> is Scripts, Assets or a
    /// folder under either; the class is named like the file.
    /// </summary>
    public object Create(string name, string folder = "Scripts")
    {
        if (!ClassName().IsMatch(name) || ReservedTypes.Contains(name))
            throw new ArgumentException("Use a PascalCase C# type name such as Rotate or PlayerMovement.");
        var file = ProjectAssets.InFolder(folder.Trim('/'), name + ".cs");
        CheckUniqueName(file);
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

    /// <summary>
    /// Moves or renames a script. A move keeps the class, so nodes that use it keep working; a rename also renames the
    /// class declaration, since the drag-and-drop attach finds the behaviour by file name.
    /// </summary>
    public string Move(string file, string destination)
    {
        using var locked = project.Lock();
        var source = SourcePath(file);
        var target = SourcePath(destination);
        if (!File.Exists(source)) throw new FileNotFoundException($"Script '{file}' was not found.");
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException($"'{destination}' already exists.");
        var oldName = Path.GetFileNameWithoutExtension(source);
        var newName = Path.GetFileNameWithoutExtension(target);
        if (oldName != newName)
        {
            if (!ClassName().IsMatch(newName) || ReservedTypes.Contains(newName))
                throw new ArgumentException("Use a PascalCase C# type name such as Rotate or PlayerMovement.");
            CheckUniqueName(destination, except: Normalize(file));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (oldName == newName) File.Move(source, target);
        else
        {
            var text = Workspace.Read(source);
            Workspace.Write(target, Regex.Replace(text, $@"\b(class|struct|record)(\s+){oldName}\b", $"$1$2{newName}"), overwrite: false);
            File.Delete(source);
        }
        return Normalize(destination);
    }

    public void Delete(string file)
    {
        using var locked = project.Lock();
        var path = SourcePath(file);
        if (!File.Exists(path)) throw new FileNotFoundException($"Script '{file}' was not found.");
        File.Delete(path);
    }

    /// <summary>Two scripts with one file name would both claim the same Scripts.Name class.</summary>
    private void CheckUniqueName(string file, string? except = null)
    {
        var name = Path.GetFileName(file);
        var clash = List().FirstOrDefault(other => other != except && Path.GetFileName(other).Equals(name, StringComparison.OrdinalIgnoreCase));
        if (clash is not null) throw new IOException($"{clash} already defines a script named {Path.GetFileNameWithoutExtension(name)}.");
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
        string? originalProject = null)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (project.Lock())
            foreach (var file in List()) files.Add(file, File.ReadAllBytes(Path.Combine(project.PathOnDisk, file)));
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
            var pathMap = ScriptProject.Escape(snapshot) + "=" + ScriptProject.Escape(originalProject ?? project.PathOnDisk);
            ScriptProject.Create("Sources/", pathMap: pathMap).Save(csproj);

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
                .Replace(Path.Combine(directory, "Sources"), originalProject ?? project.PathOnDisk)
                .Replace(csproj, AssemblyName);
            if (process.ExitCode != 0) throw new InvalidOperationException(diagnostics);
            var dll = Path.Combine(directory, "bin", configuration, ScriptProject.Framework, AssemblyName + ".dll");
            return new(await File.ReadAllBytesAsync(dll, cancellationToken), diagnostics);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static string Normalize(string file) => file.Replace('\\', '/');

    /// <summary>The absolute path of a project-relative script such as <c>Scripts/Rotate.cs</c> or <c>Assets/Enemies/Zombie.cs</c>.</summary>
    private string SourcePath(string file)
    {
        if (string.IsNullOrWhiteSpace(file) || !file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .cs path relative to the project, under Scripts/ or Assets/.");
        var segments = Normalize(file).Split('/');
        if (segments.Length < 2 || !Workspace.ScriptRoots.Contains(segments[0], StringComparer.Ordinal))
            throw new ArgumentException($"Scripts live under Scripts/ or Assets/; '{file}' is outside both.");
        foreach (var segment in segments[1..^1])
            if (segment is "" or "." or ".." || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException($"Invalid folder name '{segment}'.");
        Workspace.CheckName(Path.GetFileNameWithoutExtension(segments[^1]));
        var path = project.PathOnDisk;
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
