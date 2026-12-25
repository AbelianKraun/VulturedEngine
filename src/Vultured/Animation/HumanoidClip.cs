namespace Vultured;

/// <summary>
/// A clip that was made for one character and plays on any other that has an avatar. <see cref="For"/> works it out for the
/// skeleton of the other once; from then on it is a clip like those the model came with.
/// </summary>
public sealed class HumanoidClip
{
    private readonly HumanoidRig _rig;

    /// <param name="model">The model that the clip was made for.</param>
    /// <param name="clip">The name of one of its clips.</param>
    /// <param name="avatar">Null is the avatar of its import settings, or the one that the names of its bones tell.</param>
    /// <exception cref="ArgumentException">The model has no such clip, or it is no humanoid.</exception>
    public HumanoidClip(ImportedModel model, string clip, HumanoidAvatar? avatar = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        Model = model;
        Clip = model.Animations.FirstOrDefault(item => item.Name == clip) ?? throw new ArgumentException($"'{model.Name}' has no clip '{clip}'.", nameof(clip));
        _rig = HumanoidRig.Of(model, avatar);
    }

    public ImportedModel Model { get; }
    /// <summary>The clip as it was made, for the nodes of <see cref="Model"/>.</summary>
    public AnimationClip Clip { get; }

    /// <summary>
    /// The clip for the nodes of <paramref name="target"/>: the bones turn as those of the source do from their reference pose,
    /// and the hips move by the length of the legs. A clip that does not move the hips animates only the parts that it did.
    /// </summary>
    /// <param name="avatar">Null is the avatar of the model's import settings, or the one that the names of its bones tell.</param>
    /// <param name="name">What the new clip is called. Null keeps the name.</param>
    /// <exception cref="ArgumentException">The model is no humanoid, or the avatar is of another one.</exception>
    public AnimationClip For(ImportedModel target, HumanoidAvatar? avatar = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        return HumanoidRig.Of(target, avatar).Take(_rig, Clip, name ?? Clip.Name);
    }

    /// <summary>
    /// A model of the skeleton of <paramref name="target"/> alone with this clip on it. <see cref="GltfWriter.Write"/> makes a
    /// file of it.
    /// </summary>
    /// <exception cref="ArgumentException">The model is no humanoid, or the avatar is of another one.</exception>
    public ImportedModel Bake(ImportedModel target, HumanoidAvatar? avatar = null, string? name = null)
    {
        var clip = For(target, avatar, name);
        return new(clip.Name, [.. target.Nodes.Select(static node => node with { Mesh = -1, Skin = -1, Camera = -1, Light = -1, MorphWeights = [] })],
            target.Roots, [], [], [], target.Skins, [clip]) { Avatar = avatar ?? target.Avatar };
    }
}
