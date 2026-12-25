using System.IO.Compression;
using System.Text.Json;

namespace Vultured.Editor;

/// <summary>What <c>template.json</c> says about the project next to it.</summary>
/// <param name="Preview">An image next to <c>template.json</c>.</param>
/// <param name="MinimumEngine">The oldest Vultured that runs the project, such as 0.1.9.</param>
/// <param name="Web">Whether the project also runs in the web player.</param>
/// <param name="Order">Place in the list; templates with the same order go by name.</param>
internal sealed record TemplateManifest(string Name, string Description = "", string? Preview = null, string[]? Tags = null,
    string? MinimumEngine = null, bool Web = false, int Order = 100, int Version = 1);

/// <param name="Id">The folder name, which commands accept as well as the display name.</param>
/// <param name="Shipped">Whether the template came with the editor. The others belong to the user.</param>
/// <param name="Checkout">The Git repository it was read from, or null.</param>
internal sealed record ProjectTemplate(string Id, string Folder, TemplateManifest Manifest, bool Shipped, TemplateCheckout? Checkout = null)
{
    public string? PreviewFile => Manifest.Preview is { } name ? Path.Combine(Folder, name) : null;

    /// <summary>Why this editor cannot create a project from the template, or null when it can.</summary>
    public string? Problem => Manifest.MinimumEngine is { } minimum && Version.Parse(minimum) > PortableUpdateInstaller.CurrentVersion
        ? $"Needs Vultured {minimum} or later." : null;
}

/// <summary>
/// Projects to start from. A template is an ordinary project folder with a <c>template.json</c>; the editor ships some in
/// <c>Templates</c> next to its binaries, the user's are in the profile, and next to those are the ones read from Git.
/// </summary>
internal sealed class ProjectTemplates(string shipped, string user)
{
    public const string ManifestFile = "template.json";
    public const string Default = "starter-3d";
    private const long MaximumExpandedSize = 4L * 1024 * 1024 * 1024;

    public string UserFolder => user;

    /// <summary>The Git repositories that hold templates.</summary>
    public TemplateSources Sources { get; init; } = new(Path.Combine(Path.GetDirectoryName(user)!, "TemplateSources"));

    public static ProjectTemplates ForUser() =>
        new(Path.Combine(AppContext.BaseDirectory, "Templates"), Path.Combine(EditorLogFile.Folder, "Templates"));

    /// <summary>The usable templates, shipped ones first. A damaged one is reported in the log and left out.</summary>
    public ProjectTemplate[] List() => [.. In(shipped, isShipped: true), .. In(user, isShipped: false), .. FromSources()];

    private IEnumerable<ProjectTemplate> FromSources()
    {
        foreach (var checkout in Sources.List())
        {
            ProjectTemplate template;
            try { template = From(checkout); }
            catch (Exception error) when (IsExpected(error))
            {
                Log.Warning($"The template of {checkout.Source.Address} is left out. {error.Message}");
                continue;
            }
            yield return template;
        }
    }

    internal static ProjectTemplate From(TemplateCheckout checkout) => Read(checkout.TemplateFolder) with { Id = checkout.Id, Checkout = checkout };

    private static IEnumerable<ProjectTemplate> In(string root, bool isShipped)
    {
        if (!Directory.Exists(root)) return [];
        var found = new List<ProjectTemplate>();
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            if (!File.Exists(Path.Combine(folder, ManifestFile))) continue;
            try { found.Add(Read(folder, isShipped)); }
            catch (Exception error) when (IsExpected(error)) { Log.Warning($"Template '{folder}' is left out. {error.Message}"); }
        }
        return found.OrderBy(template => template.Manifest.Order).ThenBy(template => template.Manifest.Name, StringComparer.OrdinalIgnoreCase);
    }

    internal static bool IsExpected(Exception error) =>
        error is IOException or InvalidDataException or JsonException or ArgumentException or UnauthorizedAccessException or NotSupportedException;

    internal static ProjectTemplate Read(string folder, bool shipped = false)
    {
        var manifest = JsonSerializer.Deserialize<TemplateManifest>(Workspace.Read(Path.Combine(folder, ManifestFile)), Workspace.Json);
        if (manifest is not { Version: 1 } || string.IsNullOrWhiteSpace(manifest.Name))
            throw new InvalidDataException($"Invalid or unsupported {ManifestFile}.");
        if (manifest.MinimumEngine is { } minimum && !System.Version.TryParse(minimum, out _))
            throw new InvalidDataException($"{ManifestFile} has the invalid engine version '{minimum}'.");
        if (manifest.Preview is { } preview && (preview != Path.GetFileName(preview) || preview is "" or "." or ".."))
            throw new InvalidDataException($"The preview must be a file next to {ManifestFile}.");
        _ = new Workspace(folder).Settings;
        return new(new DirectoryInfo(folder).Name, folder, manifest with { Description = manifest.Description ?? "" }, shipped);
    }

    /// <summary>
    /// Creates a project from <paramref name="template"/>: an identifier or display name from <see cref="List"/>, a
    /// template's folder or a <c>.zip</c> of one.
    /// </summary>
    public Workspace Create(string template, string destination, string name)
    {
        if (template.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var extracted = Directory.CreateTempSubdirectory("vultured-template-");
            try { return TemplateProject.Create(Extract(template, extracted.FullName), destination, name); }
            finally { extracted.Delete(recursive: true); }
        }
        return TemplateProject.Create(Find(template), destination, name);
    }

    /// <summary>
    /// The same for a template that may also be in a Git repository: an https address, or the path of a repository whose
    /// root is no template or for which <paramref name="reference"/> or <paramref name="folder"/> asks for a part of it.
    /// </summary>
    /// <returns>The project, and the source of its untrusted scripts when they came from Git.</returns>
    public async Task<(Workspace Project, TemplateSource? Source)> Create(string template, string? reference, string? folder,
        string destination, string name, CancellationToken token)
    {
        var part = reference is not null || folder is not null;
        ProjectTemplate found;
        if (part || TemplateSource.IsUrl(template) || Matches(List(), template).Length == 0 && TemplateSource.IsRepository(template)
            && !File.Exists(Path.Combine(template, ManifestFile)))
            found = From(await Sources.Open(TemplateSource.At(template, reference, folder), token));
        else if (template.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return (Create(template, destination, name), null);
        else found = Find(template);
        return (TemplateProject.Create(found, destination, name), found.Checkout?.Source);
    }

    private static ProjectTemplate[] Matches(ProjectTemplate[] all, string template)
    {
        var matches = all.Where(item => item.Id.Equals(template, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length > 0 ? matches : [.. all.Where(item => item.Manifest.Name.Equals(template, StringComparison.OrdinalIgnoreCase))];
    }

    public ProjectTemplate Find(string template)
    {
        var all = List();
        var matches = Matches(all, template);
        if (matches.Length == 1) return matches[0];
        if (matches.Length > 1)
            throw new ArgumentException($"Several templates are named '{template}'. Use a template's folder instead: {string.Join(", ", matches.Select(item => item.Folder))}");
        if (File.Exists(Path.Combine(template, ManifestFile))) return Read(Path.GetFullPath(template));
        throw new ArgumentException($"There is no template '{template}'. Available: {string.Join(", ", all.Select(item => item.Id))}.");
    }

    /// <summary>Adds a zipped template to the user's folder, under another folder name when its own is taken.</summary>
    public ProjectTemplate Import(string zip)
    {
        var staging = Path.Combine(user, ".import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var template = Extract(zip, staging);
            var target = NewFolder(template.Manifest.Name, number: true);
            Directory.Move(template.Folder, target);
            return Read(target);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }

    /// <summary>
    /// Saves <paramref name="project"/> as a template and returns it. Without <paramref name="output"/> it joins the user's
    /// templates; otherwise that is a new folder, or a new <c>.zip</c> file to share.
    /// </summary>
    /// <param name="preview">A PNG or JPEG for the card, or null for none.</param>
    public string Save(Workspace project, TemplateManifest manifest, string? preview = null, string? output = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifest.Name);
        var zip = output?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) == true;
        var target = output is null ? NewFolder(manifest.Name.Trim()) : Path.GetFullPath(output);
        if (Path.Exists(target)) throw new IOException($"'{target}' already exists.");
        if (!Path.GetRelativePath(project.PathOnDisk, target).StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(Path.GetRelativePath(project.PathOnDisk, target)))
            throw new ArgumentException("Save the template outside the project.");
        var parent = Path.GetDirectoryName(target)!;
        var staging = zip ? Directory.CreateTempSubdirectory("vultured-template-").FullName
            : Path.Combine(parent, ".template-" + Guid.NewGuid().ToString("N"));
        try
        {
            TemplateProject.Save(project, staging, manifest with { Name = manifest.Name.Trim() }, preview);
            Directory.CreateDirectory(parent);
            if (zip) ZipFile.CreateFromDirectory(staging, target, CompressionLevel.Optimal, includeBaseDirectory: false);
            else Directory.Move(staging, target);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
        return target;
    }

    /// <param name="number">Adds a number to a name that is taken, instead of refusing it.</param>
    private string NewFolder(string name, bool number = false)
    {
        var stem = Workspace.ProjectStem(name).ToLowerInvariant();
        var taken = List().Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var copy = 1; ; copy++)
        {
            var id = copy == 1 ? stem : $"{stem}-{copy}";
            var target = Path.Combine(user, id);
            if (!taken.Contains(id) && !Path.Exists(target)) return target;
            if (!number) throw new IOException($"A template named '{id}' already exists. Choose another name.");
        }
    }

    /// <summary>Accepts the project at the root of the archive or in its only folder, as file managers and GitHub pack one.</summary>
    private static ProjectTemplate Extract(string zip, string folder)
    {
        using (var archive = ZipFile.OpenRead(zip))
        {
            if (archive.Entries.Sum(entry => entry.Length) > MaximumExpandedSize)
                throw new InvalidDataException("The template is too large to extract.");
            archive.ExtractToDirectory(folder);
        }
        if (!File.Exists(Path.Combine(folder, ManifestFile)) && Directory.GetDirectories(folder) is [var only]) folder = only;
        if (!File.Exists(Path.Combine(folder, ManifestFile)))
            throw new InvalidDataException($"The archive has no {ManifestFile}, so it is not a Vultured template.");
        return Read(folder);
    }
}
