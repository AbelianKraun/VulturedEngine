namespace Vultured;

/// <summary>
/// The breakable objects of a scene, from <c>App.Breakables</c>: makes and names the pieces they break into, and tells about
/// everything that breaks. <c>App.GetBreakable(node)</c> is one of them; <see cref="Scene.DebrisBudget"/> limits what they leave.
/// </summary>
public sealed class Breakables
{
    private readonly Scene _scene;

    internal Breakables(Scene scene) => _scene = scene;

    /// <summary>Raised after pieces came off any breakable object.</summary>
    public event Action<BreakEvent>? Broken
    {
        add => _scene.Breakables.Broken += value;
        remove => _scene.Breakables.Broken -= value;
    }

    /// <summary>The nodes with pieces that came off, oldest first.</summary>
    public IReadOnlyList<Node> Debris => [.. _scene.Breakables.Debris.Select(static debris => debris.Node)];

    /// <summary>Names a fracture for the settings of this scene, as the key of an asset would. A name in use takes the new one from the next object on.</summary>
    public void Register(string name, FractureData fracture)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(fracture);
        _scene.Breakables.Register(name, fracture);
    }

    /// <summary>
    /// Cuts the mesh a node draws and gives the node a Breakable component with the pieces, or keeps the one it has. It takes
    /// from milliseconds to a second: do it while the scene loads, or in the editor, which saves the pieces as an asset.
    /// </summary>
    /// <returns>The pieces; assign them to <see cref="Breakable.Fracture"/> of other nodes with the same mesh.</returns>
    /// <exception cref="InvalidOperationException">The node draws no mesh that is kept on the CPU.</exception>
    /// <exception cref="ArgumentException">The settings are out of range, or the mesh has no volume to cut.</exception>
    public FractureData Fracture(Node node, FractureSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(node);
        var mesh = node.MeshRenderer?.Mesh?.Source ?? throw new InvalidOperationException($"Node '{node.Name}' has no mesh to break.");
        var data = FractureData.Create(mesh, (settings ?? new()).For(node), node.Components?.MeshRenderer?.Mesh);
        if (node.Components?.Breakable is null) node.Components = (node.Components ?? new()) with { Breakable = new() };
        var breakable = node.Runtime.Breakable!;
        breakable.Fracture = data;
        _scene.Breakables.Adopt(node)?.Whole();
        return data;
    }

    /// <summary>Removes everything that came off, at once.</summary>
    public void ClearDebris() => _scene.Breakables.ClearDebris();
}

public sealed partial class Scene
{
    internal const int DefaultDebrisBudget = 200;

    private SceneBreakables? _breakables;
    internal SceneBreakables Breakables => _breakables ??= new(this);
    internal Func<string, FractureData?>? ResolveFracture { get; set; }

    /// <summary>How many bodies the breakable objects may leave lying around. Beyond it the oldest go first.</summary>
    public int DebrisBudget
    {
        get;
        set => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    } = DefaultDebrisBudget;
}

public sealed partial class AppServices
{
    /// <summary>The breakable objects of the scene: their pieces, what came off them, and an event for all that breaks.</summary>
    public Breakables Breakables => field ??= new(_scene);

    /// <summary>
    /// The Breakable component of <paramref name="node"/> at runtime, or null when it has none: hit it, break it, repair it and
    /// ask which pieces are left. Add one through <see cref="Node.Components"/> or with <see cref="Breakables.Fracture"/>.
    /// </summary>
    public Breakable? GetBreakable(Node node) => _scene.Breakables.Adopt(node);
}
