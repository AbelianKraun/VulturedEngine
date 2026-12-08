using System;
using System.Numerics;
using Vultured;

namespace Showcases;

public sealed class Logo : Behaviour
{
    private float _rotation;

    public override void Update(Vultured.Time time)
    {
        _rotation += time.Delta;
        var yaw = 0.19f + MathF.Sin(_rotation * 0.55f) * 0.24f;
        Node.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(yaw, 0, 0);
    }
}
