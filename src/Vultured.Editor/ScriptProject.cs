using System.Reflection;
using System.Xml.Linq;
using Silk.NET.Input;

namespace Vultured.Editor;

internal static class ScriptProject
{
    public const string AssemblyName = "Vultured.Scripts";
    public const string Framework = "net11.0";
    public const string DefaultConfiguration = "Debug";

    /// <summary>The compile glob for every script under <paramref name="project"/>, a path prefix ending in '/' or empty.</summary>
    public static string Includes(string project) => project + ScriptSources.Root + "/**/*.cs";

    public static XElement Create(string project, string? sourceProject = null, string? pathMap = null) =>
        new("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk"),
            new XElement("PropertyGroup",
                new XElement("AssemblyName", AssemblyName),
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
