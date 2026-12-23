using System.Numerics;
using Vultured;

namespace Scripts;

/// <summary>Rises and sways. The <see cref="BubbleGame"/> that spawned it decides when it is popped or gone.</summary>
public sealed class Bubble : Behaviour
{
    [Range(0.1, 5), Tooltip("Metres per second.")]
    public float RiseSpeed = 1.4f;
    [Range(0, 2), Tooltip("Metres to each side.")]
    public float Sway = 0.35f;

    private Vector3 _start;
    private float _age;

    public override void Start() => _start = Node.Transform.Position;

    public override void Update(Time time)
    {
        _age += time.Delta;
        Node.Transform.Position = _start + new Vector3(MathF.Sin(_age * 1.7f) * Sway, _age * RiseSpeed, 0);
    }
}
