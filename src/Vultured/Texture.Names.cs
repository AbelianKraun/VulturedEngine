namespace Vultured;

public unsafe partial class Texture
{
    /// <summary>How <see cref="SolidColor"/> begins the names of textures that nobody named, which stand in for maps that are not set.</summary>
    internal const string SolidName = "Solid ";

    /// <summary>For tools: the file, or what the maker of the texture called it.</summary>
    internal string Name => _creation.Name;
}
