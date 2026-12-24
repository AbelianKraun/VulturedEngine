using System.Reflection;
using System.Xml.Linq;
using Silk.NET.Input;

namespace Vultured.Editor;

internal static class ScriptProject
{
    /// <summary>The scripts assembly of a project that names no namespace of its own.</summary>
    public const string AssemblyName = "Vultured.Scripts";
    public const string DefaultNamespace = "Scripts";
    public const string Framework = "net11.0";
    public const string DefaultConfiguration = "Debug";

    /// <summary>The compile glob for every script under <paramref name="project"/>, a path prefix ending in '/' or empty.</summary>
    public static string Includes(string project) => project + ScriptSources.Root + "/**/*.cs";

    /// <summary>The namespace of the project's scripts, which also names their assembly; null without one of its own.</summary>
    public static string? NamespaceOf(Workspace project) =>
        Directory.Exists(project.PathOnDisk) && Directory.EnumerateFiles(project.PathOnDisk, "*" + Workspace.ProjectExtension).Any()
            ? project.Settings.ScriptNamespace : null;

    /// <param name="scriptNamespace">See <see cref="NamespaceOf"/>.</param>
    public static XElement Create(string project, string? scriptNamespace = null, string? sourceProject = null, string? pathMap = null) =>
        new("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk"),
            new XElement("PropertyGroup",
                new XElement("AssemblyName", scriptNamespace ?? AssemblyName),
                new XElement("RootNamespace", scriptNamespace ?? DefaultNamespace),
                new XElement("TargetFramework", Framework),
                new XElement("LangVersion", "15.0"),
                new XElement("ImplicitUsings", "enable"),
                new XElement("Nullable", "enable"),
                new XElement("AllowUnsafeBlocks", "true"),
                new XElement("EnableNETAnalyzers", "false"),
                // The scene assigns [SerializeField] fields, which the compiler cannot see.
                new XElement("NoWarn", "$(NoWarn);CS0649"),
                new XElement("EnableDefaultCompileItems", "false"),
                new XElement("DebugType", new XAttribute("Condition", "'$(Configuration)' == 'Debug'"), "embedded"),
                new XElement("DebugType", new XAttribute("Condition", "'$(Configuration)' == 'Release'"), "none"),
                pathMap is null ? null : new XElement("PathMap", pathMap)),
            new XElement("ItemGroup",
                new XElement("Compile", new XAttribute("Include", Includes(project))),
                // The tests of the game: here for the code editor, and compiled only for a test run.
                new XElement("Compile", new XAttribute("Include", project + ScriptSources.TestRoot + "/**/*.cs")),
                sourceProject is null ? Reference(typeof(Behaviour).Assembly)
                    : new XElement("ProjectReference", new XAttribute("Include", Escape(sourceProject)),
                        new XElement("ExcludeAssets", "all"), new XElement("Private", "false")),
                Reference(typeof(IInputContext).Assembly),
                Reference(typeof(Silk.NET.Maths.Vector2D<>).Assembly),
                Reference(typeof(Silk.NET.Vulkan.Vk).Assembly)));

    private static XElement Reference(Assembly assembly) => new("Reference",
        new XAttribute("Include", assembly.GetName().Name!),
        new XElement("HintPath", Escape(assembly.Location)), new XElement("Private", "false"));

    internal static string Escape(string value) =>
        string.Concat(value.Select(c => "%$@();?*',=".Contains(c) ? $"%{(int)c:X2}" : c.ToString()));
}
