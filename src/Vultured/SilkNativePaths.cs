using System.Runtime.CompilerServices;
using Silk.NET.Core.Loader;

namespace Vultured;

/// <summary>
/// Makes Silk.NET find its native libraries (GLFW, OpenAL, shaderc) on every Linux distribution. Its own lookup in
/// runtimes/ maps a fixed list of distributions to linux-*, and Ubuntu is not in it. The .NET host has already worked out
/// the right folders, so they are searched last. ShaderBake compiles this file too.
/// </summary>
internal static class SilkNativePaths
{
#pragma warning disable CA2255 // Any Silk.NET API can be the first one used, so this has to run when the assembly loads.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Register()
    {
        if (PathResolver.Default is not DefaultPathResolver resolver) return;
        var folders = (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        resolver.Resolvers.Add(name => Path.IsPathRooted(name) ? [] : folders.Select(folder => Path.Combine(folder, name)));
    }
}
