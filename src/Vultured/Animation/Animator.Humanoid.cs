namespace Vultured;

public sealed partial class Animator
{
    // The shared clips that cannot play, with the reason, as the library stood at its version.
    private readonly Dictionary<string, string> _refused = new(StringComparer.Ordinal);
    private int _refusedVersion;

    /// <summary>Where clips named <c>model#clip</c> come from, given by the scene that runs the animator.</summary>
    internal AnimationLibrary? Library { get; set; }
    /// <summary>Keeps a shared clip that cannot play from being reported, for a player that is made again and again.</summary>
    internal bool Quiet { get; set; }

    /// <summary>
    /// The bones of the model by which clips of other characters play on it: the avatar of its import settings, or null when
    /// the names of its bones tell enough. Setting one makes the shared clips it has anew; null goes back.
    /// </summary>
    /// <exception cref="ArgumentException">The avatar is of another model.</exception>
    public HumanoidAvatar? Avatar
    {
        get => Model.Avatar;
        set
        {
            Model.Avatar = value;
            _refused.Clear();
            Evaluate();
        }
    }

    /// <summary>
    /// Adds a clip of another character, made for this model, that <see cref="Play(string, float, bool)"/>, blend spaces and
    /// layers find by <paramref name="name"/>. A clip named <c>Models/Walks.glb#Walk</c> comes from
    /// <see cref="AppServices.AnimationLibrary"/> by itself the first time something names it.
    /// </summary>
    /// <returns>The index of the clip.</returns>
    /// <exception cref="ArgumentException">The name is empty or taken, or the model is no humanoid.</exception>
    public int AddClip(string name, HumanoidClip clip)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(clip);
        return Own(name) >= 0 ? throw new ArgumentException($"There is already a clip '{name}'.", nameof(name)) : Model.AddClip(name, clip);
    }

    /// <summary>Removes a clip that <see cref="AddClip"/> or the animation library added. What was playing it is left with nothing, and so is a
    /// blend space or a state of a controller that names it, until a clip of the same name is added.</summary>
    /// <returns>False when there is no clip of the name, or it is one of the model's own.</returns>
    public bool RemoveClip(string name)
    {
        var index = Own(name);
        if (index < 0 || !Model.RemoveClip(index)) return false;
        foreach (var layer in _layers) layer.Forget(index);
        if (index < _events.Count) _events[index] = default;
        Evaluate();
        return true;
    }

    /// <summary>Whether the clip at <paramref name="index"/> was made for another character.</summary>
    public bool IsShared(int index) => Model.IsShared(index);

    private int Own(string name)
    {
        for (var i = 0; i < Model.Clips.Count; i++)
            if (Model.Clips[i].Name == name && Model.Clips[i] != ModelInstance.Removed) return i;
        return -1;
    }

    /// <summary>Why <see cref="FindClip"/> did not find a shared clip, to end a message with; empty for any other name.</summary>
    internal string Refusal(string name) => _refused.TryGetValue(name, out var reason) ? $" {reason}" : "";

    private int Share(string name)
    {
        if (Library is null || AnimationLibrary.Split(name) is null) return -1;
        if (_refusedVersion != Library.Version) _refused.Clear();
        _refusedVersion = Library.Version;
        if (_refused.ContainsKey(name)) return -1;
        try { return Model.AddClip(name, Library.Get(name)); }
        catch (ArgumentException error)
        {
            _refused[name] = error.Message;
            if (!Quiet) Log.Write(LogLevel.Warning, $"Animator on '{Model.Root.Name}' cannot play '{name}'. {error.Message}", new(LogTopic.Game, Model.Root));
            return -1;
        }
    }
}
