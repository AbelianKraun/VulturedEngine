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
        finally { folder.Delete(recursive: true); }
    }

    public static object Describe(ProjectTemplate template) => new
    {
        template = template.Id, template.Manifest.Name, template.Manifest.Description, tags = template.Manifest.Tags ?? [], template.Manifest.Web,
        template.Manifest.MinimumEngine, template.Shipped, template.Problem, template.Folder,
    };
}

internal sealed partial class EditorTools
{
    private static readonly string[] WithoutProject = ["template_list", "project_create"];

    /// <summary>Whether an operation works without an open project.</summary>
    internal static bool NeedsProject(string operation) => !WithoutProject.Contains(operation, StringComparer.Ordinal);

    private Operation[] ProjectTemplateTools() =>
    [
        Sync("template_list", "List the project templates that came with the editor and the user's own.", true, _ =>
            new { templates = ProjectTemplates.ForUser().List().Select(TemplateTools.Describe).ToArray(), userFolder = ProjectTemplates.ForUser().UserFolder }),
        Sync("project_create", "Create a project from a template. The new project gets its own name, script namespace and asset GUIDs.", false, a =>
        {
            var created = ProjectTemplates.ForUser().Create(a.TextOrNull("template") ?? ProjectTemplates.Default,
                Path.GetFullPath(a.Text("directory"), project.PathOnDisk), a.Text("name"));
            ProjectIde.Generate(created);
            return new { project = created.Settings, directory = created.PathOnDisk, scenes = created.ListScenes(), scripts = new ScriptSources(created).List() };
        }, [Value("name", "Name of the new project."), Value("directory", "Folder of the new project, absolute or relative to this one. It must not hold a project."),
            Value("template", $"Template from template_list, a template folder or a template .zip file. Defaults to {ProjectTemplates.Default}.", false)]),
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
}
