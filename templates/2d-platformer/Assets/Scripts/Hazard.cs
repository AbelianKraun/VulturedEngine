using Vultured;

namespace Scripts;

/// <summary>Sends the player back. It needs a Rigid body 2D whose collider is a trigger.</summary>
public sealed class Hazard : Behaviour
{
    public override void OnTriggerEnter(Node other) => App.GetBehaviour<Player>(other)?.Respawn();
}
