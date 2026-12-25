using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Vultured.Logic;

/// <summary>What a task says after each step.</summary>
public enum LogicStatus
{
    Running,
    Succeeded,
    Failed,
}

/// <summary>
/// Offers a class derived from <see cref="LogicTask"/> or <see cref="LogicCondition"/> to the state machines and behaviour trees of the
/// project. Its public fields are the properties of the node, with the attributes that fields of behaviours take.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class LogicNodeAttribute(string name, string category = "Project") : Attribute
{
    /// <summary>What the editor calls it.</summary>
    public string Name { get; } = name;
    /// <summary>The group of the editor's menu.</summary>
    public string Category { get; } = category;
    public string Description { get; init; } = "";
}

/// <summary>A string field that names a value of the blackboard. The editor offers the values of the given types, or all.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class BlackboardKeyAttribute(params BlackboardType[] types) : Attribute
{
    public BlackboardType[] Types { get; } = types;
}

/// <summary>What tasks and conditions share. Each place in a graph has an object of its own for as long as its node lives.</summary>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]
public abstract class LogicPart
{
    /// <summary>The graph that runs this.</summary>
    public LogicRunner Runner { get; internal set; } = null!;
    /// <summary>The node with the graph.</summary>
    public Node Node => Runner.Node;
    public Scene Scene => Runner.Scene;
    public AppServices App => Runner.App;
    public Blackboard Blackboard => Runner.Blackboard;

    /// <summary>Runs once, when the graph is made, with the fields set.</summary>
    public virtual void Created() { }

    /// <summary>Runs once, when the node or the scene is gone.</summary>
    public virtual void Released() { }

    /// <summary>The label of a class, from its attribute.</summary>
    internal static string LabelOf(Type type) => type.GetCustomAttribute<LogicNodeAttribute>()?.Name ?? type.Name;
}

/// <summary>
/// Something a character does. Every start has one <see cref="Exit"/>, also when the task is broken off. It all runs on the
/// main thread in the fixed step, 1/60 s of game time.
/// </summary>
public abstract class LogicTask : LogicPart
{
    /// <summary>Begins the task.</summary>
    public virtual void Enter() { }

    /// <summary>Runs in each step from the one that begins the task until it no longer says <see cref="LogicStatus.Running"/>.</summary>
    public abstract LogicStatus Update(Time time);

    /// <summary>Ends the task, after its last <see cref="Update"/> or before one when something else takes over.</summary>
    public virtual void Exit() { }

    /// <summary>Writes what a running task needs to go on after a save game loads.</summary>
    public virtual void Save(SaveSection state) { }

    /// <summary>Goes on with what <see cref="Save"/> wrote, in place of <see cref="Enter"/>. Begins anew unless overridden.</summary>
    public virtual void Load(SaveSection state) => Enter();
}

/// <summary>A question about the game that transitions and guards ask in every step, so it should be quick and change nothing.</summary>
public abstract class LogicCondition : LogicPart
{
    public abstract bool Check();
}

/// <summary>An event that a graph sent with a Send event task, for <see cref="Behaviour.OnLogicEvent"/>.</summary>
public readonly record struct LogicEvent(string Name, LogicRunner Runner);

/// <summary>Stands in for a class that the project no longer has: the task fails and the condition never holds.</summary>
internal sealed class MissingTask : LogicTask
{
    public override LogicStatus Update(Time time) => LogicStatus.Failed;
}

/// <inheritdoc cref="MissingTask"/>
internal sealed class MissingCondition : LogicCondition
{
    public override bool Check() => false;
}
