using System.Runtime.CompilerServices;
using Vultured.Physics;

namespace Vultured;

/// <summary>
/// The ragdolls of a scene, from <c>App.Ragdolls</c>: makes and names the profiles that characters fall by, and finds the
/// characters. <c>App.GetCharacterRagdoll</c> drives one.
/// </summary>
public sealed class Ragdolls
{
    private readonly Scene _scene;

    internal Ragdolls(Scene scene) => _scene = scene;

    /// <summary>The characters of the scene with a Ragdoll component.</summary>
    public IReadOnlyList<Node> Characters => [.. _scene.Ragdolls.All.Select(static ragdoll => ragdoll.Node)];

    /// <summary>
    /// Gives <paramref name="profile"/> a name that Ragdoll components find it by, before any asset of that name. Characters
    /// that use the name take it at once; one that lies stands up for it.
    /// </summary>
    /// <returns>The registered copy, with its <see cref="RagdollProfile.Key"/>.</returns>
    /// <exception cref="ArgumentException">The name is empty or a value of the profile is out of range.</exception>
    public RagdollProfile Register(string name, RagdollProfile profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();
        return _scene.Ragdolls.Register(name, profile);
    }

    /// <summary>The profile with a registered name or an asset key, or null.</summary>
    public RagdollProfile? Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        try { return _scene.Ragdolls.Resolve(name); }
        catch (Exception error) when (error is KeyNotFoundException or IOException or InvalidDataException or ArgumentException) { return null; }
    }

    /// <summary>
    /// Does what the wizard of the editor does: makes a ragdoll for the model of <paramref name="node"/>'s Animator, registers
    /// it, and gives the node a Ragdoll component that uses it, or changes the one it has.
    /// </summary>
    /// <param name="name">The name to register it by. Null takes one from the node.</param>
    /// <exception cref="ArgumentException">The node has no Animator with a model, or <see cref="RagdollFit.Create"/> cannot make one.</exception>
    public RagdollProfile Create(Node node, RagdollFitOptions? options = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(node);
        var model = _scene.Ragdolls.AnimatorOf(node)?.Model.Data
            ?? throw new ArgumentException($"'{node.Name}' has no Animator whose model a ragdoll could be made of.", nameof(node));
        var profile = Register(name ?? $"{node.Name} {node.Id:N}", RagdollFit.Create(model, options));
        node.Components = (node.Components ?? new()) with { CharacterRagdoll = (node.Components?.CharacterRagdoll ?? new()) with { Profile = profile.Key! } };
        return profile;
    }
}

public sealed partial class Scene
{
    private SceneRagdolls? _ragdolls;
    internal SceneRagdolls Ragdolls => _ragdolls ??= new(this);
    internal Func<string, RagdollProfile?>? ResolveRagdoll { get; set; }
}

public sealed partial class AppServices
{
    /// <summary>The ragdolls of the scene: makes them from models, names them and finds the characters that have one.</summary>
    public Ragdolls Ragdolls => field ??= new(_scene);

    /// <summary>
    /// The Ragdoll component of <paramref name="node"/> at runtime, or null when it has none: let the character fall, get it up
    /// and make it flinch. Add one through <see cref="Node.Components"/> or with <see cref="Ragdolls.Create"/>.
    /// </summary>
    public CharacterRagdoll? GetCharacterRagdoll(Node node) => _scene.Ragdolls.Adopt(node);

    internal (Node Node, CharacterController? Character)? CharacterOver(Node node) => CharacterAbove(node);
}

/// <summary>What a running scene keeps of its ragdolls.</summary>
internal sealed class SceneRagdolls(Scene scene)
{
    private static readonly ConditionalWeakTable<ImportedModel, RagdollProfile> Made = new();
    private readonly List<CharacterRagdoll> _all = [];
    private readonly Dictionary<string, RagdollProfile> _registered = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RagdollProfile> _resolved = new(StringComparer.Ordinal);
    private Dictionary<Node, Animator>? _animators;
    private long _edits = -1;

    /// <summary>Makes the bodies; null where there is no rigid body simulation.</summary>
    public IRagdollWorld? World { get; private set; }
    /// <summary>The Character component that carries a node.</summary>
    public Func<Node, (Node Node, CharacterController? Character)?>? CharacterAbove { get; private set; }

    public IReadOnlyList<CharacterRagdoll> All
    {
        get
        {
            Collect();
            return _all;
        }
    }

    /// <summary>What it holds per node, for tests of leaks.</summary>
    public int Tracked => _all.Count;

    public void Connect(Dictionary<Node, Animator> animators, IRagdollWorld? world, Func<Node, (Node Node, CharacterController? Character)?> characterAbove) =>
        (_animators, World, CharacterAbove, _edits) = (animators, world, characterAbove, -1);

    public void Disconnect()
    {
        foreach (var ragdoll in _all.ToArray()) Leave(ragdoll);
        _registered.Clear();
        _resolved.Clear();
        (_animators, World, CharacterAbove, _edits) = (null, null, null, -1);
    }

    public Animator? AnimatorOf(Node node) => _animators?.GetValueOrDefault(node);

    public RagdollProfile Register(string name, RagdollProfile profile)
    {
        foreach (var ragdoll in _all) ragdoll.Retry(name);
        return _registered[name] = profile with { Key = name };
    }

    /// <exception cref="KeyNotFoundException">Nobody knows the key.</exception>
    public RagdollProfile Resolve(string key)
    {
        if (_registered.TryGetValue(key, out var profile) || _resolved.TryGetValue(key, out profile)) return profile;
        return scene.ResolveRagdoll?.Invoke(key) is { } found ? _resolved[key] = found with { Key = key } : throw new KeyNotFoundException($"There is no ragdoll '{key}'.");
    }

    public RagdollProfile? ProfileOf(RagdollSettings settings, Animator animator) => settings.Profile.Length > 0 ? Resolve(settings.Profile)
        : animator.Model.Data is { } model ? Made.GetValue(model, static model => RagdollFit.Create(model))
        : throw new ArgumentException("the Animator plays no imported model, so name a profile.");

    public CharacterRagdoll? Adopt(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Runtime.CharacterRagdoll is not { } ragdoll) return null;
        if (ragdoll.Scene is null && _animators is not null && InScene(node))
        {
            ragdoll.Scene = this;
            _all.Add(ragdoll);
        }
        return ragdoll;
    }

    private bool InScene(Node node)
    {
        while (node.Parent is { } parent) node = parent;
        return node == scene.Root;
    }

    public void Leave(CharacterRagdoll ragdoll)
    {
        ragdoll.Release();
        ragdoll.Scene = null;
        _all.Remove(ragdoll);
    }

    /// <summary>The nodes leave the scene: their bodies go with them.</summary>
    public void Remove(IReadOnlyList<Node> nodes)
    {
        foreach (var node in nodes)
            if (_all.Find(ragdoll => ragdoll.Node == node) is { } ragdoll) Leave(ragdoll);
    }

    /// <summary>Once a frame, before the physics.</summary>
    public void Update(float seconds)
    {
        if (_animators is null) return;
        Collect();
        for (var index = 0; index < _all.Count; index++) _all[index].Update(seconds);
    }

    private void Collect()
    {
        if (_edits == Node.Edits || _animators is null) return;
        _edits = Node.Edits;
        for (var index = _all.Count - 1; index >= 0; index--)
            if (_all[index].Node.Components?.CharacterRagdoll is null) Leave(_all[index]);
        Look(scene.Root);

        void Look(Node node)
        {
            if (node.Components?.CharacterRagdoll is not null) Adopt(node);
            var children = node.Children;
            for (var index = 0; index < children.Count; index++) Look(children[index]);
        }
    }
}
