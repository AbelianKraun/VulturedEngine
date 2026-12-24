using System.Numerics;
using Vultured.Physics;
using Vultured.Physics2D;

namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>The project's collision matrix for the 2D world.</summary>
    internal CollisionMatrix? CollisionMatrix2D { get; init; }
    internal Physics2DScene Scene2D => field ??= new(_scene, CollisionMatrix2D, Surfaces);

    /// <summary>
    /// The scene's 2D physics: rays, casts and overlaps, and bodies and joints made without components. It is made on first
    /// use and works the same on desktop and in the browser.
    /// </summary>
    public PhysicsWorld2D Physics2D => Scene2D.World;

    /// <summary>The running body of the node's Rigid body 2D component, or null when it has none.</summary>
    public PhysicsBody2D? GetBody2D(Node node) => Scene2D.GetBody(node);

    /// <summary>The running character of the node's Character 2D component, or null when it has none.</summary>
    public CharacterController2D? GetCharacter2D(Node node) => Scene2D.GetCharacter(node);

    /// <summary>The running joint of the node's Joint 2D component, or null when it has none or it broke.</summary>
    public Joint2D? GetJoint2D(Node node) => Scene2D.GetJoint(node);

    private SavedMotion? ReadMotion2D(Node node) => GetBody2D(node) is { Motion: BodyMotion.Dynamic } body
        ? new(new(body.LinearVelocity, 0), new(0, 0, body.AngularVelocity)) : null;

    /// <summary>Sets the velocity of the node's 2D body, or stops the fall of its character. The bodies follow a moved node by themselves.</summary>
    private void RestoreMotion2D(Node node, bool moved, SavedMotion? motion)
    {
        if (moved && GetCharacter2D(node) is { } character) character.Velocity = Vector2.Zero;
        if (motion is not { } saved || GetBody2D(node) is not { Motion: BodyMotion.Dynamic } body) return;
        body.LinearVelocity = new(saved.Linear.X, saved.Linear.Y);
        body.AngularVelocity = saved.Angular.Z;
    }
}
