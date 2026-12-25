using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Vultured.Editor;

/// <summary>Copies a project into a template and a template into a new project, without what belongs to one machine.</summary>
internal static class TemplateProject
{
    private const int PreviewWidth = 640;
    private const int PreviewHeight = 360;

    // What the project's .gitignore leaves out, plus the files the editor generates again for each project.
    private static readonly HashSet<string> LocalFolders = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "obj", ".git", ".vs", ".vscode", ".idea", ".cache", ".build-cache", "Library", "Build", "Builds", "artifacts", ".editor-views" };
    private static readonly HashSet<string> LocalFiles = new(StringComparer.OrdinalIgnoreCase)
        { ".editor.lock", ".editor-layout.ini", ".editor-preferences.json", ".editor-preferences.json.bak", ProjectTemplates.ManifestFile };
    private static readonly JsonSerializerOptions Indented = new(Workspace.Json) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Creates a project called <paramref name="name"/> in <paramref name="destination"/>, which may hold unrelated files.</summary>
    public static Workspace Create(ProjectTemplate template, string destination, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        name = name.Trim();
        if (template.Problem is { } problem) throw new NotSupportedException($"{template.Manifest.Name}: {problem}");
        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (Directory.Exists(destination) && Directory.EnumerateFiles(destination, "*" + Workspace.ProjectExtension).Any())
            throw new IOException("This project already exists.");

        var source = new Workspace(template.Folder);
        var settings = source.Settings;
        var scriptNamespace = NamespaceFor(name);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var staging = destination + ".new-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            CopyProject(source, staging);
            if (template.Manifest.Preview is { } preview) File.Delete(Path.Combine(staging, preview));
            var manifest = new Workspace(staging).ProjectFile;
            NewAssetIds(staging);
            RenameNamespace(staging, settings.ScriptNamespace ?? ScriptProject.DefaultNamespace, scriptNamespace);
            // Read again: the asset references of the build settings may have changed.
            settings = new Workspace(staging).Settings;
            File.Delete(manifest);
            // The product name also picks the folder of the save games, which two games must not share.
            Workspace.Write(Path.Combine(staging, Workspace.ProjectStem(name) + Workspace.ProjectExtension), JsonSerializer.Serialize(settings with
            {
                Name = name, ProjectVersion = "1.0.0", ScriptNamespace = scriptNamespace,
                SceneView2D = settings.SceneView2D ?? (template.Manifest.Tags?.Contains("2D", StringComparer.OrdinalIgnoreCase) == true ? true : null),
                Build = settings.Build is { } build ? build with { Name = null, BundleId = null, Version = "1.0.0" } : null,
            }, Workspace.Json));
            MoveInto(staging, destination);
        }
        // JSON of another shape than the editor writes.
        catch (InvalidOperationException error) { throw new InvalidDataException($"The template '{template.Manifest.Name}' has a damaged asset or scene. {error.Message}", error); }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
        ProjectGitTemplates.Write(destination);
        return new Workspace(destination);
    }

    /// <summary>Writes <paramref name="project"/>, as last saved, to the new folder <paramref name="destination"/> as a template.</summary>
    public static void Save(Workspace project, string destination, TemplateManifest manifest, string? preview)
    {
        Directory.CreateDirectory(destination);
        using (project.Lock())
        {
            _ = project.Settings;
            CopyProject(project, destination);
        }
        foreach (var meta in Metadata(destination)) ForgetImportSource(meta);
        if (preview is not null) WritePreview(preview, Path.Combine(destination, "preview.png"));
        Workspace.Write(Path.Combine(destination, ProjectTemplates.ManifestFile), JsonSerializer.Serialize(
            manifest with { Preview = preview is null ? null : "preview.png" }, Indented) + "\n");
    }

    private static void CopyProject(Workspace source, string destination)
    {
        var solution = Path.ChangeExtension(source.ProjectFile, ".slnx");
        foreach (var file in Directory.EnumerateFiles(source.PathOnDisk).Where(file => !IsLink(file)))
            if (!LocalFiles.Contains(Path.GetFileName(file)) && !file.EndsWith(".user", StringComparison.OrdinalIgnoreCase)
                && !(ProjectIde.IsGenerated(file) && (file == solution || Path.GetFileName(file) == ProjectIde.Scripts)))
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (var folder in Directory.EnumerateDirectories(source.PathOnDisk).Where(folder => !IsLink(folder)))
        {
            // An export has its report at its root, and mostly its manifest too; on macOS that one is inside the app bundle.
            if (LocalFolders.Contains(Path.GetFileName(folder)) || File.Exists(Path.Combine(folder, PlayerPackage.Manifest))
                || File.Exists(Path.Combine(folder, BuildReport.FileName))) continue;
            CopyFolder(folder, Path.Combine(destination, Path.GetFileName(folder)));
        }

        void CopyFolder(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.EnumerateFiles(from).Where(file => !IsLink(file)))
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            foreach (var folder in Directory.EnumerateDirectories(from).Where(folder => !IsLink(folder)))
                if (Path.GetFileName(folder) is not (".cache" or ".git")) CopyFolder(folder, Path.Combine(to, Path.GetFileName(folder)));
        }
    }

    private static bool IsLink(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private static void MoveInto(string staging, string destination)
    {
        if (!Directory.Exists(destination))
        {
            Directory.Move(staging, destination);
            return;
        }
        // A repository made beforehand keeps its own Git files.
        var files = Files(staging, "*").Where(file => !(Path.GetRelativePath(staging, file) is ".gitignore" or ".gitattributes" && Path.Exists(Target(file)))).ToArray();
        if (files.Select(Target).FirstOrDefault(Path.Exists) is { } clash)
            throw new IOException($"'{clash}' already exists. Choose another folder.");
        foreach (var folder in Directory.EnumerateDirectories(staging, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Target(folder));
        foreach (var file in files) File.Move(file, Target(file));

        string Target(string entry) => Path.Combine(destination, Path.GetRelativePath(staging, entry));
    }

    private static IEnumerable<string> Metadata(string project) => Files(Path.Combine(project, "Assets"), "*" + ProjectAssets.MetaExtension);

    private static IEnumerable<string> Documents(string project) =>
        [.. Files(Path.Combine(project, "Scenes"), "*.json"), .. Files(Path.Combine(project, "Assets"), "*.json"),
            .. Directory.EnumerateFiles(project, "*" + Workspace.ProjectExtension)];

    private static IEnumerable<string> Files(string folder, string pattern) =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories) : [];

    /// <summary>Gives every asset its own GUID, so assets can later move between two projects made from one template.</summary>
    private static void NewAssetIds(string project)
    {
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var meta in Metadata(project).ToArray())
        {
            var data = ReadMetadata(meta);
            var id = Guid.NewGuid().ToString("D");
            ids[data["guid"] is JsonValue old && old.TryGetValue<string>(out var text) ? text : throw new InvalidDataException($"'{Path.GetFileName(meta)}' has no asset GUID.")] = id;
            data["guid"] = id;
            Workspace.Write(meta, data.ToJsonString(Indented));
        }
        if (ids.Count == 0) return;
        foreach (var file in Documents(project).ToArray())
            Rewrite(file, text => Regex.Replace(text, @"(?<=\bguid:)[0-9a-fA-F-]{36}", match => ids.GetValueOrDefault(match.Value, match.Value)));
    }

    private static JsonObject ReadMetadata(string meta) =>
        JsonNode.Parse(Workspace.Read(meta)) as JsonObject ?? throw new InvalidDataException($"'{Path.GetFileName(meta)}' is not the metadata of an asset.");

    /// <summary>The path an asset was imported from says nothing on another computer, except about its author.</summary>
    private static void ForgetImportSource(string meta)
    {
        var data = ReadMetadata(meta);
        if (data["settings"] is JsonObject settings && settings.Remove("source")) Workspace.Write(meta, data.ToJsonString(Indented));
    }

    /// <summary>A C# namespace for a project name: My game becomes MyGame. It never hides a type or namespace that scripts use.</summary>
    internal static string NamespaceFor(string name)
    {
        var words = Regex.Split(name, @"[^\p{L}\p{Nd}]+").Where(word => word.Length > 0);
        var result = string.Concat(words.Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
        if (result.Length == 0) return ScriptProject.DefaultNamespace;
        if (char.IsDigit(result[0])) result = "_" + result;
        return KnownNames.Value.Contains(result) ? result + "Game" : result;
    }

    // Inside a namespace called Scene, the type Scene of a using directive is out of reach.
    private static readonly Lazy<HashSet<string>> KnownNames = new(() =>
        new[] { typeof(object), typeof(Enumerable), typeof(Stack<>), typeof(Console), typeof(Regex), typeof(System.Numerics.Vector3),
                typeof(Behaviour), typeof(Silk.NET.Input.Key), typeof(Silk.NET.Maths.Vector2D<>), typeof(Silk.NET.Vulkan.Vk) }
            .Select(type => type.Assembly).Distinct().SelectMany(assembly => assembly.GetExportedTypes())
            .SelectMany(type => (type.Namespace ?? "").Split('.').Append(type.Name.Split('`')[0]))
            .ToHashSet(StringComparer.Ordinal));

    /// <summary>
    /// Renames the namespace of the scripts, in their sources and where scenes and prefabs name a behaviour. Code outside a
    /// declaration or a using directive changes only where it names a type or a namespace that the scripts declare.
    /// </summary>
    private static void RenameNamespace(string project, string from, string to)
    {
        if (from == to) return;
        var old = Regex.Escape(from);
        string[] scripts = [.. Files(Path.Combine(project, ScriptSources.Root), "*.cs"), .. Files(Path.Combine(project, ScriptSources.TestRoot), "*.cs")];
        var declared = scripts.Select(Workspace.Read).Where(text => Regex.IsMatch(text, $@"\bnamespace\s+{old}\b"))
            .SelectMany(text => Regex.Matches(text, $@"\b(?:class|struct|record|interface|enum)\s+(?<name>\w+)|\bnamespace\s+{old}\.(?<name>\w+)"))
            .Select(match => match.Groups["name"].Value).Distinct().ToArray();
        var pattern = $@"(?<=\bnamespace\s+){old}(?=\s*[.;{{\r\n])|(?<=\busing\s+(?:static\s+)?(?:\w+\s*=\s*)?(?:global::)?){old}(?=\s*[.;])";
        if (declared.Length > 0) pattern += $@"|(?<![\w.]){old}(?=\.(?:{string.Join('|', declared)})\b)";
        foreach (var file in scripts) Rewrite(file, text => Regex.Replace(text, pattern, to.Replace("$", "$$")));

        // A saved scene writes the letters outside ASCII of a type name as \u escapes.
        var escaped = JsonEncodedText.Encode(from).Value;
        foreach (var file in Documents(project).ToArray())
        {
            var content = Workspace.Read(file);
            if (!content.Contains(from + ".", StringComparison.Ordinal) && !content.Contains(escaped + ".", StringComparison.OrdinalIgnoreCase)) continue;
            Rewrite(file, text =>
            {
                var root = JsonNode.Parse(text)!;
                return RenameBehaviours(root, name => name.StartsWith(from + ".", StringComparison.Ordinal) ? to + name[from.Length..] : name)
                    ? root.ToJsonString(Indented) : text;
            });
        }
    }

    /// <summary>The scenes, prefabs and other documents that name a behaviour type, with their text under its new name.</summary>
    internal static List<(string File, string Before, string After)> PlanTypeRename(string project, string from, string to)
    {
        var edits = new List<(string, string, string)>();
        var escaped = JsonEncodedText.Encode(from).Value;
        foreach (var file in Documents(project))
        {
            var text = Workspace.Read(file);
            if (!text.Contains(from, StringComparison.Ordinal) && !text.Contains(escaped, StringComparison.OrdinalIgnoreCase)) continue;
            var root = JsonNode.Parse(text)!;
            if (RenameBehaviours(root, name => name == from ? to : name)) edits.Add((file, text, root.ToJsonString(Indented)));
        }
        return edits;
    }

    private static bool RenameBehaviours(JsonNode? node, Func<string, string> rename)
    {
        var changed = false;
        if (node is JsonArray items)
        {
            foreach (var item in items) changed |= RenameBehaviours(item, rename);
            return changed;
        }
        if (node is not JsonObject data) return false;
        foreach (var (key, value) in data.ToArray())
        {
            if (key == "behaviours" && value is JsonArray types)
            {
                for (var index = 0; index < types.Count; index++)
                    if (types[index] is JsonValue type && type.TryGetValue<string>(out var name) && rename(name) is var renamed && renamed != name)
                        (types[index], changed) = (renamed, true);
            }
            else if (key == "behaviourFields" && value is JsonObject fields)
            {
                foreach (var (name, values) in fields.ToArray())
                {
                    var renamed = rename(name);
                    if (renamed == name) continue;
                    fields.Remove(name);
                    fields[renamed] = values;
                    changed = true;
                }
            }
            else changed |= RenameBehaviours(value, rename);
        }
        return changed;
    }

    /// <summary>Writes the file only when its text changes, keeping its byte order mark.</summary>
    private static void Rewrite(string file, Func<string, string> edit)
    {
        var bytes = File.ReadAllBytes(file);
        var mark = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var text = Encoding.UTF8.GetString(bytes, mark, bytes.Length - mark);
        var edited = edit(text);
        if (edited != text) File.WriteAllBytes(file, [.. bytes.AsSpan(0, mark), .. Encoding.UTF8.GetBytes(edited)]);
    }

    /// <summary>Crops an image to 16:9 and shrinks it to card size.</summary>
    private static void WritePreview(string source, string destination)
    {
        using var input = File.OpenRead(source);
        var image = CookedTexture.ReadImage(input);
        var pixels = TemplatePreviews.Fit(image.Data, image.Width, image.Height, PreviewWidth, PreviewHeight);
        PngEncoder.Save(destination, PreviewWidth, PreviewHeight, pixels);
    }
}
