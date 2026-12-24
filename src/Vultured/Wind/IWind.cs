using System.Numerics;

namespace Vultured;

/// <summary>
/// The wind at a point: the one question everything that air moves asks. <see cref="Scene.Wind"/> answers it for a scene; an
/// engine system or a script that simulates something takes an <see cref="IWind"/>, so a test can hand it any other.
/// </summary>
public interface IWind
{
    /// <summary>
    /// Velocity of the air in m/s at a world position: the global wind with its gusts, plus every Wind zone there. It
    /// allocates nothing and may be called from several threads.
    /// </summary>
    /// <param name="layers">Layers of what asks, such as its node's <see cref="Node.LayerMask"/>. Zones for other layers do not count.</param>
    /// <param name="global">False leaves out the global wind, for things that only a Wind zone should move.</param>
    Vector3 At(Vector3 position, uint layers = uint.MaxValue, bool global = true);
}
