namespace Vultured.Physics;

/// <summary>What leaves marks in soft ground, see <see cref="SceneGroundMarks"/>.</summary>
public sealed unsafe partial class PhysicsWorld
{
    internal IReadOnlyList<CharacterController> Characters => _characters;
    internal List<Vehicle> Vehicles { get; } = [];
}
