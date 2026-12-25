using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Vultured.Editor;

internal sealed record ScriptArtifact(byte[]? Assembly, string Diagnostics)
{
    /// <summary>The compiler's warnings.</summary>
    public Problem[] Problems { get; init; } = [];
}

internal sealed partial class ScriptSources(Workspace project)
{
    public const string AssemblyName = ScriptProject.AssemblyName;
    /// <summary>The one project folder whose C# files compile into the scripts assembly, anywhere below it, as in Unity.</summary>
    public const string Root = "Assets";
    /// <summary>The project folder of the game's tests. It compiles together with the scripts, but only to run the tests.</summary>
    public const string TestRoot = "Tests";
    /// <summary>Where new projects and the CLI put behaviours unless told otherwise.</summary>
    public const string DefaultFolder = Root + "/Scripts";

    internal static bool IsValidName(string name) => ClassName().IsMatch(name) && !ReservedTypes.Contains(name);

    /// <summary>Every C# file under Assets/, relative to the project, with '/' separators, e.g. <c>Assets/Enemies/Zombie.cs</c>.</summary>
    public string[] List() => List(Root);

    /// <summary>Every C# file of the tests, such as <c>Tests/DoorTests.cs</c>.</summary>
    public string[] ListTests() => List(TestRoot);

    private string[] List(string root) => !Directory.Exists(Path.Combine(project.PathOnDisk, root)) ? []
        : Directory.EnumerateFiles(Path.Combine(project.PathOnDisk, root), "*.cs", Recursive)
            .Select(path => Path.GetRelativePath(project.PathOnDisk, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal).ToArray();

    /// <summary>
    /// Writes a Behaviour template to <c>&lt;folder&gt;/&lt;name&gt;.cs</c>, where <paramref name="folder"/> is Assets or a folder
    /// under it; the class is named like the file.
    /// </summary>
    public object Create(string name, string folder = DefaultFolder)
    {
        if (!IsValidName(name))
            throw new ArgumentException("Use a PascalCase C# type name such as Rotate or PlayerMovement.");
        var file = ProjectAssets.InFolder(folder.Trim('/'), name + ".cs");
        CheckUniqueName(file);
        var scriptNamespace = ScriptProject.NamespaceOf(project) ?? ScriptProject.DefaultNamespace;
        var source = $$"""
            using System.Numerics;
            using Vultured;

            namespace {{scriptNamespace}};

            public sealed class {{name}} : Behaviour
            {
                [Range(-360, 360), Tooltip("Degrees per second.")]
                public float Speed = 60;

                public override void Update(Vultured.Time time)
                {
                    var step = Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians(Speed) * time.Delta);
                    Node.Transform.Rotation = Quaternion.Normalize(Node.Transform.Rotation * step);
                }
            }
            """;
        Write(file, source, overwrite: false);
        return new { file, type = $"{scriptNamespace}.{name}" };
    }

    /// <summary>
    /// Moves or renames a script. A move keeps the class, so nodes that use it keep working; a rename also renames the
    /// class with its constructors, since the drag-and-drop attach finds the behaviour by file name, and the type in the
    /// saved scenes and prefabs that use it.
    /// </summary>
    public string Move(string file, string destination)
    {
        using var locked = project.Lock();
        var source = SourcePath(file);
        var target = SourcePath(destination);
        if (!File.Exists(source)) throw new FileNotFoundException($"Script '{file}' was not found.");
        var recased = ProjectAssets.OnlyCaseDiffers(source, target);
        if (File.Exists(target) && !recased || Directory.Exists(target)) throw new IOException($"'{destination}' already exists.");
        var oldName = Path.GetFileNameWithoutExtension(source);
        var newName = Path.GetFileNameWithoutExtension(target);
        if (oldName != newName)
        {
            if (!IsValidName(newName))
                throw new ArgumentException("Use a PascalCase C# type name such as Rotate or PlayerMovement.");
            CheckUniqueName(destination, except: Normalize(file));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (oldName == newName) File.Move(source, target);
        else
        {
            var text = Workspace.Read(source);
            var renamed = Regex.Replace(text, $@"\b(class|struct|record)(\s+){oldName}\b", $"$1$2{newName}");
            renamed = Regex.Replace(renamed, $@"((?:\b(?:public|private|protected|internal|static)\s+|~\s*)){oldName}(?=\s*\()", $"$1{newName}");
            var edits = TemplateProject.PlanTypeRename(project.PathOnDisk, TypeIn(text, oldName), TypeIn(text, newName));
            var written = 0;
            // Under another case it is the same file, which takes its new name first.
            if (recased) File.Move(source, target);
            try
            {
                Workspace.Write(target, renamed, overwrite: recased);
                for (; written < edits.Count; written++) Workspace.Write(edits[written].File, edits[written].After);
                if (!recased) File.Delete(source);
            }
            catch
            {
                foreach (var (document, before, _) in edits.Take(written)) Workspace.Write(document, before);
                if (recased)
                {
                    Workspace.Write(target, text);
                    File.Move(target, source);
                }
                else if (File.Exists(source)) File.Delete(target);
                throw;
            }
        }
        return Normalize(destination);
    }

    /// <summary>The full name of the class <paramref name="name"/> in <paramref name="source"/>.</summary>
    private static string TypeIn(string source, string name) =>
        Regex.Match(source, @"^\s*namespace\s+([\w.]+)", RegexOptions.Multiline) is { Success: true } match ? $"{match.Groups[1].Value}.{name}" : name;

    /// <summary>The full name of the class that <paramref name="file"/> defines, by its source.</summary>
    public string TypeOf(string file) => TypeIn(Read(file), Path.GetFileNameWithoutExtension(file));

    /// <summary>The scripts and tests that name a class, which a rename leaves as they are.</summary>
    public string[] Naming(string name) => [.. List().Concat(ListTests()).Where(file => Regex.IsMatch(Read(file), $@"\b{name}\b"))];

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

    /// <summary>The script among <paramref name="files"/> that defines <paramref name="type"/>, the inverse of <see cref="BehaviourType"/>.</summary>
    public static string? SourceFile(string type, IEnumerable<string> files) =>
        files.FirstOrDefault(file => BehaviourType(file, [type]) == type);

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

    private sealed record EditorBuild(Dictionary<string, byte[]> Files, CancellationToken Session, Task<ScriptArtifact> Task);
    private readonly Lock _buildLock = new();
    private EditorBuild? _editorBuild;

    // Read the files again: watcher events can lag behind a save in the user's IDE.
    public Task<ScriptArtifact> CompileForEditor(CancellationToken session, bool force = false)
    {
        lock (_buildLock)
        {
            session.ThrowIfCancellationRequested();
            var files = Snapshot();
            if (!force && _editorBuild is { Task.IsFaulted: false, Task.IsCanceled: false } build &&
                build.Session == session && build.Files.Count == files.Count &&
                files.All(file => build.Files.TryGetValue(file.Key, out var source) && file.Value.AsSpan().SequenceEqual(source)))
                return build.Task;

            var task = CompileSnapshot(files, session, ScriptProject.DefaultConfiguration, null);
            _editorBuild = new(files, session, task);
            return task;
        }
    }

    private Dictionary<string, byte[]> Snapshot(bool tests = false)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (project.Lock())
            foreach (var file in tests ? [.. List(), .. ListTests()] : List()) files.Add(file, File.ReadAllBytes(Path.Combine(project.PathOnDisk, file)));
        return files;
    }

    public async Task<ScriptArtifact> Compile(CancellationToken cancellationToken, string configuration = ScriptProject.DefaultConfiguration,
        string? originalProject = null) =>
        await CompileSnapshot(Snapshot(), cancellationToken, configuration, originalProject);

    /// <summary>Compiles the scripts and the tests of the game into one assembly.</summary>
    public async Task<ScriptArtifact> CompileTests(CancellationToken cancellationToken) =>
        await CompileSnapshot(Snapshot(tests: true), cancellationToken, ScriptProject.DefaultConfiguration, null);

    private async Task<ScriptArtifact> CompileSnapshot(Dictionary<string, byte[]> files, CancellationToken cancellationToken,
        string configuration, string? originalProject)
    {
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

            var scriptNamespace = ScriptProject.NamespaceOf(project);
            var assemblyName = scriptNamespace ?? AssemblyName;
            var csproj = Path.Combine(directory, assemblyName + ".csproj");
            var snapshot = Path.Combine(directory, "Sources");
            var pathMap = ScriptProject.Escape(snapshot) + "=" + ScriptProject.Escape(originalProject ?? project.PathOnDisk);
            ScriptProject.Create("Sources/", scriptNamespace, pathMap: pathMap).Save(csproj);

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
                .Replace(csproj, assemblyName);
            var problems = ScriptDiagnostics.Parse(diagnostics, originalProject ?? project.PathOnDisk, failed: process.ExitCode != 0);
            if (process.ExitCode != 0) throw new ScriptCompileException(diagnostics, problems);
            var dll = Path.Combine(directory, "bin", configuration, ScriptProject.Framework, assemblyName + ".dll");
            return new(await File.ReadAllBytesAsync(dll, cancellationToken), diagnostics) { Problems = problems };
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static string Normalize(string file) => file.Replace('\\', '/');

    /// <summary>The absolute path of a project-relative script such as <c>Assets/Scripts/Rotate.cs</c>.</summary>
    private string SourcePath(string file)
    {
        if (string.IsNullOrWhiteSpace(file) || !file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .cs path relative to the project, under Assets/ or Tests/.");
        var segments = Normalize(file).Split('/');
        if (segments.Length < 2 || segments[0] is not (Root or TestRoot))
            throw new ArgumentException($"Scripts live under Assets/ and tests under Tests/; '{file}' is outside them.");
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
