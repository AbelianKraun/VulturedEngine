namespace Vultured.Editor;

internal static class TemplateTools
{
    /// <summary>A manifest that asks for the version of an installed editor. A build from source has no release number to ask for.</summary>
    public static TemplateManifest Manifest(string name, string description, string[]? tags, bool web) =>
        new(name, description, Tags: tags, MinimumEngine: PortableUpdateInstaller.IsSupported ? PortableUpdateInstaller.CurrentVersion.ToString(3) : null, Web: web);

    /// <summary>Saves the project as a template and returns its path. <paramref name="capture"/> renders the startup scene for the preview.</summary>
    public static async Task<string> Save(ProjectTemplates templates, Workspace project, TemplateManifest manifest, string? preview,
        bool capture, string? output, CancellationToken token)
    {
        if (preview is not null || !capture) return templates.Save(project, manifest, preview, output);
        var folder = Directory.CreateTempSubdirectory("vultured-preview-");
        try
        {
            var image = Path.Combine(folder.FullName, "preview.png");
            await RenderCapture.Run(project, null, image, frames: 90, editor: false, validation: false, token);
            return templates.Save(project, manifest, image, output);
        }
        finally { WorkFolder.Delete(folder.FullName); }
    }

    /// <summary>What the dialog's Save to means, or null for the user's own templates. A template cannot go into the project, so a relative path starts beside it.</summary>
    public static string? OutputPath(Workspace project, string typed)
    {
        var path = typed.Trim().Trim('"');
        var folder = Path.TrimEndingDirectorySeparator(project.PathOnDisk);
        return path.Length == 0 ? null : Path.GetFullPath(path, Path.GetDirectoryName(folder) ?? folder);
    }

    public static object Describe(ProjectTemplate template) => new
    {
        template = template.Id, template.Manifest.Name, template.Manifest.Description, tags = template.Manifest.Tags ?? [], template.Manifest.Web,
        template.Manifest.MinimumEngine, template.Shipped, template.Problem, template.Folder,
        source = template.Checkout is { } checkout ? Describe(checkout) : null,
    };

    public static object Describe(TemplateCheckout checkout) => new
    {
        id = checkout.Id, checkout.Source.Address, checkout.Source.Reference, checkout.Source.Folder, checkout.Commit, checkout.Fetched,
    };
}

internal sealed partial class EditorTools
{
    private static readonly string[] WithoutProject = ["template_list", "project_create", "template_source_add", "template_source_refresh", "template_source_remove"];

    /// <summary>Whether an operation works without an open project.</summary>
    internal static bool NeedsProject(string operation) => !WithoutProject.Contains(operation, StringComparer.Ordinal);

    private Operation[] ProjectTemplateTools() =>
    [
        Sync("template_list", "List the project templates that came with the editor, the user's own and those of the remembered Git repositories.", true, _ =>
            new { templates = ProjectTemplates.ForUser().List().Select(TemplateTools.Describe).ToArray(), userFolder = ProjectTemplates.ForUser().UserFolder,
                sources = ProjectTemplates.ForUser().Sources.List().Select(TemplateTools.Describe).ToArray() }),
        Async("project_create", "Create a project from a template. The new project gets its own name, script namespace and asset GUIDs.", false, async (a, token) =>
        {
            var (created, source) = await ProjectTemplates.ForUser().Create(a.TextOrNull("template") ?? ProjectTemplates.Default, a.TextOrNull("ref"), a.TextOrNull("folder"),
                Path.GetFullPath(a.Text("directory"), project.PathOnDisk), a.Text("name"), token);
            ProjectIde.Generate(created);
            return new { project = created.Settings, directory = created.PathOnDisk, scenes = created.ListScenes(), scripts = new ScriptSources(created).List(), warning = source?.Notice };
        }, [Value("name", "Name of the new project."), Value("directory", "Folder of the new project, absolute or relative to this one. It must not hold a project."),
            Value("template", $"Template from template_list, a template folder, a template .zip file, or the https address or path of a Git repository. Defaults to {ProjectTemplates.Default}.", false),
            .. SourcePart()]),
        Async("template_source_add", "Read a template from a Git repository and remember it for new projects, also offline. Nothing of it runs.", false, async (a, token) =>
            TemplateTools.Describe(ProjectTemplates.From(await ProjectTemplates.ForUser().Sources.Fetch(TemplateSource.At(a.Text("address"), a.TextOrNull("ref"), a.TextOrNull("folder")), token))),
            [Value("address", "https address, or the path of a repository on this computer."), .. SourcePart()]),
        Async("template_source_refresh", "Read a remembered template repository again. The copy on disk stays when that fails.", false, async (a, token) =>
        {
            var sources = ProjectTemplates.ForUser().Sources;
            return TemplateTools.Describe(ProjectTemplates.From(await sources.Fetch(sources.Find(a.Text("source")).Source, token)));
        }, [Value("source", "Identifier from the sources of template_list.")]),
        Sync("template_source_remove", "Forget a template repository and delete its copy. Projects made from it stay.", false, a =>
        {
            ProjectTemplates.ForUser().Sources.Remove(a.Text("source"));
            return new { removed = a.Text("source") };
        }, [Value("source", "Identifier from the sources of template_list.")]),
        Async("project_save_template", "Save this project, as last saved, as a template without build outputs, caches and editor layout.", false, async (a, token) =>
        {
            var output = a.TextOrNull("output") is { } path ? Path.GetFullPath(path, project.PathOnDisk) : null;
            var preview = a.TextOrNull("preview") is { } image ? Path.GetFullPath(image, project.PathOnDisk) : null;
            var manifest = TemplateTools.Manifest(a.Text("name"), a.TextOrNull("description") ?? "", a.Strings("tags"), a.Flag("web") ?? false);
            return new { template = await TemplateTools.Save(ProjectTemplates.ForUser(), project, manifest, preview, a.Flag("capture") ?? false, output, token) };
        }, [Value("name", "Display name of the template."), Value("description", "What the project contains.", false),
            new Parameter("tags", "array", "Short labels for the card.", false, ElementType: "string"),
            Flag("web", "The project runs in the web player.", false),
            Value("preview", "Image for the card, absolute or relative to this project.", false),
            Flag("capture", "Render the startup scene for the card. Requires a Vulkan display.", false),
            Value("output", "New folder or .zip file outside the project. Defaults to the user's templates.", false)]),
    ];

    private static Parameter[] SourcePart() =>
    [
        Value("ref", "Branch, tag or whole commit hash of the Git repository. Defaults to its default branch.", false),
        Value("folder", "The template's folder in the Git repository. Defaults to its root.", false),
    ];
}
