namespace Vultured;

/// <summary>
/// The clips that any humanoid of the scene can play, from <c>App.AnimationLibrary</c>. A clip is named by its model and its
/// own name, as in <c>Models/Walks.glb#Walk</c>, wherever an Animator, an animator controller, a blend space or a cutscene
/// names one. Every model of the project with humanoid bones is in it; a script adds others by name.
/// </summary>
public sealed class AnimationLibrary
{
    private const char Separator = '#';

    private readonly Scene _scene;
    private readonly Dictionary<string, (ImportedModel Model, HumanoidAvatar? Avatar)> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HumanoidClip> _clips = new(StringComparer.Ordinal);

    internal AnimationLibrary(Scene scene) => _scene = scene;

    /// <summary>Grows when a name comes or goes, so that an animator asks again for a clip it could not get.</summary>
    internal int Version { get; private set; }

    /// <summary>The names that <see cref="Register"/> gave.</summary>
    public IReadOnlyCollection<string> Names => _models.Keys;

    /// <summary>
    /// Adds the clips of <paramref name="model"/> as <c>name#clip</c>, before any asset of that name. An animator that plays
    /// one of an earlier model of the name keeps it.
    /// </summary>
    /// <param name="avatar">Null is the avatar of the model, or the one that the names of its bones tell.</param>
    /// <exception cref="ArgumentException">The name is empty or holds a '#', or the model is no humanoid.</exception>
    public void Register(string name, ImportedModel model, HumanoidAvatar? avatar = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(model);
        if (name.Contains(Separator)) throw new ArgumentException("The name of a model in the animation library cannot hold a '#'.", nameof(name));
        _ = HumanoidRig.Of(model, avatar);
        _models[name] = (model, avatar);
        Forget(name);
    }

    /// <summary>Takes a registered model out. Animators that play its clips keep them. Returns whether there was one.</summary>
    public bool Unregister(string name)
    {
        Forget(name);
        return _models.Remove(name);
    }

    /// <summary>The names of the clips of a registered model or a model asset, as an Animator takes them.</summary>
    /// <exception cref="ArgumentException">There is no such model.</exception>
    public IReadOnlyList<string> Clips(string model) => [.. Read(model).Model.Animations.Select(clip => $"{model}{Separator}{clip.Name}")];

    /// <summary>The clip called <c>model#clip</c>, ready to be made for any character.</summary>
    /// <exception cref="ArgumentException">There is no such model or clip, or the model is no humanoid.</exception>
    public HumanoidClip Get(string clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (Split(clip) is not var (key, name)) throw new ArgumentException($"'{clip}' does not name a model and a clip, as in Models/Walks.glb#Walk.", nameof(clip));
        var (model, avatar) = Read(key);
        // A model that was imported again has other clips.
        if (_clips.TryGetValue(clip, out var known) && known.Model == model) return known;
        return _clips[clip] = new(model, name, avatar);
    }

    /// <summary>An avatar of the project (<c>.avatar</c>), for <see cref="Animator.Avatar"/> and <see cref="Register"/>.</summary>
    /// <exception cref="InvalidDataException">The file is not an avatar.</exception>
    public HumanoidAvatar LoadAvatar(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _scene.ResolveAvatar?.Invoke(key) ?? throw new FileNotFoundException($"There is no avatar '{key}'.", key);
    }

    /// <summary>The model and the clip in the name of a shared clip, or null for the name of a clip of the model itself.</summary>
    internal static (string Model, string Clip)? Split(string? clip) =>
        clip?.IndexOf(Separator) is > 0 and var at && at < clip.Length - 1 ? (clip[..at], clip[(at + 1)..]) : null;

    private (ImportedModel Model, HumanoidAvatar? Avatar) Read(string name)
    {
        if (_models.TryGetValue(name, out var registered)) return registered;
        try { return (_scene.ResolveAnimationModel?.Invoke(name) ?? throw new KeyNotFoundException(), null); }
        catch (Exception error) when (error is KeyNotFoundException or FileNotFoundException or DirectoryNotFoundException)
        {
            throw new ArgumentException($"There is no model '{name}' in the animation library or the project.", nameof(name), error);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new ArgumentException($"The model '{name}' cannot be read. {error.Message}", nameof(name), error);
        }
    }

    private void Forget(string name)
    {
        Version++;
        foreach (var clip in _clips.Keys.Where(clip => Split(clip)?.Model == name).ToArray()) _clips.Remove(clip);
    }
}

public sealed partial class Scene
{
    internal AnimationLibrary AnimationLibrary => field ??= new(this);
    /// <summary>Reads the model whose clips are shared, by its asset key.</summary>
    internal Func<string, ImportedModel>? ResolveAnimationModel { get; set; }
    internal Func<string, HumanoidAvatar?>? ResolveAvatar { get; set; }
}

public sealed partial class AppServices
{
    /// <summary>The clips that any humanoid character of the scene can play, whichever model they were made for.</summary>
    public AnimationLibrary AnimationLibrary => _scene.AnimationLibrary;
}
