using Vultured.Editor;

namespace Vultured.Tests;

public sealed class AssetPickerTests
{
    [Theory]
    [InlineData("Textures/granite.png", "Textures/granite.png")]
    [InlineData("material:Materials/Granite.material.json", "Materials/Granite.material.json")]
    [InlineData("glb:Models/Pine.glb#Trunk/0", "Models/Pine.glb")]
    [InlineData("glb:Models/Pine.glb", null)]
    [InlineData("builtin:Cube", null)]
    public void Uses_the_source_file_as_the_preview_key(string assetKey, string? expected) =>
        Assert.Equal(expected, EditorApp.AssetPreviewPath(assetKey));
}
