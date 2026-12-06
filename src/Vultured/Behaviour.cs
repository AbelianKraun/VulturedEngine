using Silk.NET.Input;

namespace Vultured;

/// <summary>A C# component attached to a scene node and run by a game host.</summary>
public abstract class Behaviour
{
    public Node Node { get; internal set; } = null!;
    public Scene Scene { get; internal set; } = null!;
    public IInputContext Input { get; internal set; } = null!;
    public AppServices App { get; internal set; } = null!;

    public virtual void Start() { }
    public virtual void Update(Time time) { }
    public virtual void Stop() { }
}
