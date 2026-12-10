using System.Numerics;
using Vultured;

internal sealed class SequenceStation : Behaviour
{
    public override void Start()
    {
        var rest = TransformKey.Capture(Node, 0);
        Scene.Timeline = new([new(Node.Id, [
            rest,
            rest with { Seconds = 1.5f, Position = rest.Position + Vector3.UnitY },
            rest with { Seconds = 3 },
        ])], Loop: true);
        Scene.StreamingZones = [new("Accent", Node.Transform.Position, 3, 5)];
    }
}
