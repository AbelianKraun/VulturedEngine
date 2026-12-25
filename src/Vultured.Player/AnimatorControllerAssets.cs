namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    public static bool IsAnimatorController(string key) => key.EndsWith(AnimatorController.Extension, StringComparison.OrdinalIgnoreCase);

    public string[] ListAnimatorControllers() => Directory.Exists(directory) ? ListFiles().Where(IsAnimatorController).ToArray() : [];

    public AnimatorController ReadAnimatorController(string key)
    {
        if (!IsAnimatorController(key)) throw new ArgumentException($"Expected an Assets path ending in {AnimatorController.Extension}.");
        using var reader = new StreamReader(Open(key));
        return AnimatorController.Parse(reader.ReadToEnd());
    }

    public void WriteAnimatorController(string key, AnimatorController controller, bool overwrite)
    {
        if (!IsAnimatorController(key)) throw new ArgumentException($"Expected an Assets path ending in {AnimatorController.Extension}.");
        controller.Validate();
        if (controller.PreviewModel is { } model && !IsModel(model) && !IsSpriteRig(model)) throw new ArgumentException($"The preview model '{model}' is neither a model nor a sprite rig.");
        var path = TextureFile(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Workspace.Write(path, controller.ToJson(), overwrite);
        _ = Metadata(key);
    }
}
