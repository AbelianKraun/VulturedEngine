using System.Numerics;

namespace Vultured;

/// <summary>The water over a point: none when the point is dry.</summary>
/// <param name="Water">The water with the lowest surface above the point.</param>
/// <param name="Depth">Metres from the point up to that surface, waves and ripples included. 0 when dry.</param>
public readonly record struct Submersion(WaterBody? Water, float Depth)
{
    public bool IsUnder => Water is not null;

    /// <summary>Of the visible water of <paramref name="scenes"/> that the point is in, the one whose surface is lowest.</summary>
    internal static Submersion At(IEnumerable<Scene> scenes, Vector3 position)
    {
        var found = default(Submersion);
        foreach (var scene in scenes) Visit(scene.Root, position, ref found);
        return found;

        static void Visit(Node node, Vector3 position, ref Submersion found)
        {
            if (!node.Visible) return;
            if (node.Runtime.Water is { } water && water.DepthAt(position) is > 0 and var depth && (found.Water is null || depth < found.Depth))
                found = new(water, depth);
            var children = node.Children;
            for (var index = 0; index < children.Count; index++) Visit(children[index], position, ref found);
        }
    }
}

/// <summary>
/// Whether the camera that draws the scene is under water, as <c>Scene.Underwater</c>. It is brought up to date once a
/// frame, after the scripts, over the water of every loaded scene; use <c>App.GetSubmersion</c> for any other point.
/// </summary>
public sealed class CameraUnderwater
{
    private readonly ScriptEvent<WaterBody> _entered = new(), _left = new();

    internal CameraUnderwater() { }

    /// <summary>The water the camera is in, or null.</summary>
    public WaterBody? Water { get; private set; }

    /// <summary>Metres from the camera up to the surface, or 0 when it is dry.</summary>
    public float Depth { get; private set; }

    public bool IsSubmerged => Water is not null;

    /// <summary>
    /// Raised when the camera goes under, with the water it is in now. Going from one water straight into another raises
    /// <see cref="Left"/> and then this. A handler that a script adds is removed with the script.
    /// </summary>
    public event Action<WaterBody> Entered { add => _entered.Add(value); remove => _entered.Remove(value); }

    /// <summary>Raised when the camera comes out, with the water it was in.</summary>
    public event Action<WaterBody> Left { add => _left.Add(value); remove => _left.Remove(value); }

    /// <summary>Tells every one of <paramref name="scenes"/> where the camera is.</summary>
    internal static void Update(IReadOnlyList<Scene> scenes, Vector3 camera)
    {
        var now = Submersion.At(scenes, camera);
        // A handler may load or unload a scene.
        foreach (var scene in scenes.ToArray()) scene.Underwater.Update(now);
    }

    private void Update(Submersion now)
    {
        var before = Water;
        (Water, Depth) = (now.Water, now.Depth);
        if (before == now.Water) return;
        if (before is not null) _left.Raise(before);
        if (now.Water is { } water) _entered.Raise(water);
    }
}

public sealed partial class Scene
{
    /// <summary>Whether the camera is under water, how deep, and events when it goes in and comes out.</summary>
    public CameraUnderwater Underwater { get; } = new();
}

public sealed partial class AppServices
{
    /// <summary>
    /// The water <paramref name="position"/> is in and how deep, over every loaded scene. Test
    /// <see cref="Submersion.IsUnder"/>; <c>Scene.Underwater</c> has the answer for the camera.
    /// </summary>
    public Submersion GetSubmersion(Vector3 position) => Submersion.At(_scene.LoadedWith ?? [_scene], position);

    /// <summary>True when <paramref name="position"/> is below the surface of a Water component.</summary>
    public bool IsUnderwater(Vector3 position) => GetSubmersion(position).IsUnder;
}
