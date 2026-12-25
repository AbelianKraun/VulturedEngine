using System.Numerics;

namespace Vultured.Logic;

public enum ValueComparison
{
    Equal,
    NotEqual,
    Less,
    AtMost,
    Greater,
    AtLeast,
}

/// <summary>Compares a value of the blackboard with a fixed one or with another value. Anything but numbers is only equal or not.</summary>
[LogicNode("Compare value", "Blackboard", Description = "Compares a value of the blackboard.")]
public sealed class Compare : LogicCondition
{
    [BlackboardKey] public string Key = "";
    public ValueComparison Is;
    [Tooltip("true, 3, 0.5, some text or x y z, as the type of the value asks.")]
    public string Value = "true";
    [BlackboardKey, Tooltip("Compares with this value of the blackboard instead.")]
    public string With = "";

    private bool _on;
    private float _number;
    private Vector3 _vector;

    public override void Created()
    {
        if (With.Length > 0 || Blackboard.TypeOf(Key) is not { } type || type == BlackboardType.Text) return;
        var value = SetValue.Parse(type, Value);
        if (type == BlackboardType.Bool) _on = value.GetValue<bool>();
        else if (type == BlackboardType.Vector) _vector = (Vector3)ScriptValue.Read(ScriptFieldKind.Vector3, value);
        else _number = Convert.ToSingle(ScriptValue.Read(ScriptFieldKind.Float, value));
    }

    public override bool Check()
    {
        var other = With.Length > 0;
        switch (Blackboard.TypeOf(Key))
        {
            case BlackboardType.Int or BlackboardType.Float:
                var (number, limit) = (Blackboard.Get<float>(Key), other ? Blackboard.Get<float>(With) : _number);
                return Is switch
                {
                    ValueComparison.Equal => number == limit,
                    ValueComparison.NotEqual => number != limit,
                    ValueComparison.Less => number < limit,
                    ValueComparison.AtMost => number <= limit,
                    ValueComparison.Greater => number > limit,
                    _ => number >= limit,
                };
            case BlackboardType.Bool: return Same(Blackboard.Get<bool>(Key) == (other ? Blackboard.Get<bool>(With) : _on));
            case BlackboardType.Vector: return Same(Blackboard.Get<Vector3>(Key) == (other ? Blackboard.Get<Vector3>(With) : _vector));
            case BlackboardType.Node: return Same(Blackboard.Get<Node>(Key) == Blackboard.Get<Node>(With));
            default: return Same(Blackboard.Get<string>(Key) == (other ? Blackboard.Get<string>(With) : Value));
        }
    }

    private bool Same(bool same) => same != (Is == ValueComparison.NotEqual);
}

/// <summary>Holds while a value of the blackboard is not empty. A node that left the scene counts as empty.</summary>
[LogicNode("Value is set", "Blackboard", Description = "Holds while a value of the blackboard is not empty.")]
public sealed class IsSet : LogicCondition
{
    [BlackboardKey] public string Key = "";

    public override bool Check() => Blackboard.IsSet(Key);
}

/// <summary>Holds while a point or a node is near, and in front when a view angle is given.</summary>
[LogicNode("Is near", "World", Description = "Holds while a point or a node is near, and within the view angle.")]
public sealed class IsNear : LogicCondition
{
    [BlackboardKey(BlackboardType.Vector, BlackboardType.Node)] public string Target = "";
    [Range(0, 100), Tooltip("Metres.")] public float Distance = 5;
    [Range(0, 360), Tooltip("Degrees of the whole cone in front of the node; 360 looks all around.")]
    public float ViewAngle = 360;

    public override bool Check()
    {
        if (!Blackboard.TryGetPosition(Target, out var target)) return false;
        var world = Node.WorldMatrix;
        var way = target - world.Translation;
        if (way.LengthSquared() > Distance * Distance) return false;
        if (ViewAngle >= 360 || way.LengthSquared() < 1e-6f) return true;
        var forward = Vector3.TransformNormal(-Vector3.UnitZ, world);
        return Vector3.Dot(Vector3.Normalize(way), Vector3.Normalize(forward)) >= MathF.Cos(ViewAngle * MathF.PI / 360);
    }
}

/// <summary>Holds for the one step that follows an event; see <see cref="LogicRunner.Send"/>.</summary>
[LogicNode("Event was sent", "Flow", Description = "Holds for one step after an event was sent.")]
public sealed class EventSent : LogicCondition
{
    public string Event = "";

    public override bool Check() => Runner.Heard(Event);
}
