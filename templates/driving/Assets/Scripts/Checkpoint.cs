using Vultured;

namespace Scripts;

/// <summary>Tells the <see cref="LapTimer"/> above it that the car drove through. The gate's Physics body is a trigger.</summary>
public sealed class Checkpoint : Behaviour
{
    public override void OnTriggerEnter(Node other)
    {
        // Barrels can roll through a gate too.
        if (other.Components?.Vehicle is not null) App.GetBehaviour<LapTimer>(Node.Parent!)?.Pass(Node);
    }
}
