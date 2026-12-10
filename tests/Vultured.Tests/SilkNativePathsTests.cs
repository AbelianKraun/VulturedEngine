using System.Runtime.CompilerServices;
using Silk.NET.Core.Loader;

namespace Vultured.Tests;

public class SilkNativePathsTests
{
    [Fact]
    public void SilkSearchesTheFoldersTheHostResolved()
    {
        RuntimeHelpers.RunModuleConstructor(typeof(Scene).Module.ModuleHandle);
        var folders = ((string)AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES")!)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

        // The versioned GLFW name: Silk.NET asks for .so.3.3 and the package ships .so.3.
        var targets = PathResolver.Default.EnumeratePossibleLibraryLoadTargets("libglfw.so.3.3").ToArray();

        Assert.NotEmpty(folders);
        Assert.All(folders, folder => Assert.Contains(Path.Combine(folder, "libglfw.so.3"), targets));
    }
}
