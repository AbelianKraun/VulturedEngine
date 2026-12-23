using System.Diagnostics.CodeAnalysis;
using Silk.NET.Input;

namespace Vultured;

/// <summary>
/// A C# component attached to a scene node and run by a game host. Its public fields and properties of the supported types
/// are editable per node and set before <see cref="Start"/>; see <see cref="BehaviourFields"/>.
/// </summary>
// The browser build trims unused members. This keeps the fields of every script, which only reflection sets.
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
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
