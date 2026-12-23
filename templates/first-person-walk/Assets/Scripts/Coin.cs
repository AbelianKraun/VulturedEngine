using System.Numerics;
using Vultured;

namespace Scripts;

/// <summary>Spins, and tells the <see cref="CoinHunt"/> above it when something enters its trigger.</summary>
public sealed class Coin : Behaviour
{
    [Range(0, 720), Tooltip("Degrees per second.")]
    public float SpinSpeed = 140;

    public override void Update(Time time) =>
        Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians(SpinSpeed) * (float)time.Total);

    // The Physics body of the prefab has Trigger ticked, so the player passes through it and lands here.
    public override void OnTriggerEnter(Node other) => App.GetBehaviour<CoinHunt>(Node.Parent!)?.Collect(Node);
}
