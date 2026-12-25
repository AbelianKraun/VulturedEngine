namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    public static bool IsAvatar(string key) => key.EndsWith(HumanoidAvatar.Extension, StringComparison.OrdinalIgnoreCase);

    public string[] ListAvatars() => Directory.Exists(directory) ? ListFiles().Where(IsAvatar).ToArray() : [];

    public HumanoidAvatar ReadAvatar(string key)
    {
        if (!IsAvatar(key)) throw new ArgumentException($"'{key}' is not an avatar. Expected an Assets path ending in {HumanoidAvatar.Extension}.");
        using var reader = new StreamReader(Open(key));
        return HumanoidAvatar.Parse(reader.ReadToEnd());
    }

    public void WriteAvatar(string key, HumanoidAvatar avatar, bool overwrite)
    {
        if (!IsAvatar(key)) throw new ArgumentException($"Expected an Assets path ending in {HumanoidAvatar.Extension}.");
        avatar.Validate();
        var path = TextureFile(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Workspace.Write(path, avatar.ToJson(), overwrite);
        _ = Metadata(key);
    }

    /// <summary>Makes a model humanoid by an avatar asset, or leaves it to the names of its bones for null.</summary>
    public void SetAvatar(string model, string? avatar)
    {
        if (!IsModel(model)) throw new ArgumentException($"'{model}' is not a model.");
        if (avatar is not null) _ = ReadAvatar(avatar);
        SetImportSettings(model, ImportSettings(model) with { Avatar = avatar });
    }

    /// <summary>
    /// Whether a clip named <c>model#clip</c> is in the project and its model is humanoid. The reason says what is wrong with one that cannot play.
    /// </summary>
    /// <param name="character">The model that is to play it.</param>
    public string? SharedClipProblem(string name, ImportedModel character)
    {
        if (AnimationLibrary.Split(name) is not var (key, clip)) return $"'{name}' does not name a model and a clip.";
        try
        {
            _ = HumanoidRig.Of(character);
            // A script can register any other name.
            if (!IsModel(key)) return null;
            _ = new HumanoidClip(Read(key), clip);
            return null;
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidDataException or NotSupportedException or UnauthorizedAccessException) { return error.Message; }
    }

    /// <summary>The clips of the project's humanoid models, as an Animator names them. Models that cannot be read are left out.</summary>
    public IEnumerable<(string Name, ImportedModel Model, AnimationClip Clip)> SharedClips()
    {
        foreach (var key in ListModels())
        {
            ImportedModel model;
            try
            {
                model = Read(key);
                if (model.Animations.Count == 0) continue;
                _ = HumanoidRig.Of(model);
            }
            catch (Exception error) when (error is IOException or ArgumentException or InvalidDataException or NotSupportedException or UnauthorizedAccessException) { continue; }
            foreach (var clip in model.Animations) yield return ($"{key}#{clip.Name}", model, clip);
        }
    }

    /// <summary>The other files that go into a cooked asset: those it names itself, and the avatar in the import settings of a model.</summary>
    internal IEnumerable<string> CookDependencies(string key) =>
        IsModel(key) && ImportSettings(key).Avatar is { Length: > 0 } avatar && Has(avatar) ? ImportDependencies(key).Append(avatar) : ImportDependencies(key);

    /// <summary>What the import settings of a model take from the avatar they name, for the fingerprint of the cooked model.</summary>
    private string? AvatarText(AssetImportSettings settings)
    {
        if (settings.Avatar is not { Length: > 0 } key) return null;
        try { return Workspace.Read(CheckedPath(key)); }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>The imported model with the avatar its import settings name. One that cannot be read costs the model only its avatar.</summary>
    private static NativeAsset WithAvatar(NativeAsset asset, AssetImportSettings settings, string? text)
    {
        if (text is null || asset is not ModelAsset { Model: var model }) return asset;
        try
        {
            if (text.Length == 0) throw new InvalidDataException("The file is missing.");
            var avatar = HumanoidAvatar.Parse(text) with { Model = null };
            _ = HumanoidRig.Of(model, avatar);
            return new ModelAsset(model with { Avatar = avatar });
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException)
        {
            Log.Warning($"The model '{model.Name}' does not take the avatar '{settings.Avatar}'. {error.Message}");
            return asset;
        }
    }
}
