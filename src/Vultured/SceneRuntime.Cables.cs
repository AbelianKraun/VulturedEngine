using Vultured.Physics;
using Vultured.Physics2D;

namespace Vultured;

public sealed partial class SceneRuntime
{
    /// <summary>Lets the scene's cables meet and pull the bodies of both physics worlds.</summary>
    private void ConnectCables()
    {
        var cables = _scene.Cables;
        cables.Bodies = (node, flat) => flat ? _services.GetBody2D(node)
            : _services.GetBody(node) ?? (_vehicles.TryGetValue(node, out var vehicle) ? vehicle.Vehicle.Body : null);
        cables.Contacts = flat => flat ? new CableColliders2D(() => _services.Scene2D.World) : new CableColliders(() => _physics);
        cables.WorldGravity = () => _physics?.Gravity;
    }
}
