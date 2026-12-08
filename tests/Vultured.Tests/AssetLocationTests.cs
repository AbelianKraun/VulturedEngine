using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

public sealed class AssetLocationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured asset reveal ");

    [Fact]
    public void ResolvesProjectFoldersAndFilesWithSpaces()
    {
        var project = new Workspace(_root.FullName);
        var folder = Directory.CreateDirectory(Path.Combine(project.Assets, "My Models"));
        var file = Path.Combine(folder.FullName, "Vultured Logo.gltf");
        File.WriteAllText(file, "{}");
        var assets = new ProjectAssets(project.Assets);

        Assert.Equal(project.Assets, AssetLocation.Resolve(project, assets, "", folder: true));
        Assert.Equal(folder.FullName, AssetLocation.Resolve(project, assets, "My Models", folder: true));
        Assert.Equal(file, AssetLocation.Resolve(project, assets, "My Models/Vultured Logo.gltf", folder: false));
        Assert.Throws<IOException>(() => AssetLocation.Resolve(project, assets, "My Models", folder: false));
        Assert.Throws<FileNotFoundException>(() => AssetLocation.Resolve(project, assets, "missing.gltf", folder: false));
    }

    [Fact]
    public void RejectsFilesOutsideAssets()
    {
        var project = new Workspace(_root.FullName);
        Directory.CreateDirectory(project.Assets);
        var outside = Path.Combine(project.PathOnDisk, "other.gltf");
        File.WriteAllText(outside, "{}");
        var assets = new ProjectAssets(project.Assets);

        Assert.ThrowsAny<ArgumentException>(() => AssetLocation.Resolve(project, assets, "../other.gltf", folder: false));
        Assert.ThrowsAny<ArgumentException>(() => AssetLocation.Resolve(project, assets, outside, folder: false));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
