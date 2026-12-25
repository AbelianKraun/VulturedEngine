using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace Vultured.Logic;

/// <summary>What a value of a <see cref="Blackboard"/> holds.</summary>
public enum BlackboardType
{
    Bool,
    Int,
    Float,
    Text,
    Vector,
    /// <summary>A node of the scene. A graph is shared by scenes, so its nodes come from the component or from a script.</summary>
    Node,
}

/// <summary>A value that a graph declares, with what it starts with.</summary>
public sealed record BlackboardEntry(string Name, BlackboardType Type = BlackboardType.Bool)
{
    /// <summary>The JSON form of script fields: <c>true</c>, <c>3</c>, <c>"text"</c> or <c>{ "x": 0, "y": 1, "z": 0 }</c>. Null starts empty.</summary>
    public JsonNode? Default { get; init; }
    /// <summary>What the value is for, shown in the editor.</summary>
    public string? Note { get; init; }

    internal static ScriptFieldKind KindOf(BlackboardType type) => type switch
    {
        BlackboardType.Bool => ScriptFieldKind.Boolean,
        BlackboardType.Int => ScriptFieldKind.Integer,
        BlackboardType.Float => ScriptFieldKind.Float,
        BlackboardType.Text => ScriptFieldKind.Text,
        BlackboardType.Vector => ScriptFieldKind.Vector3,
        _ => ScriptFieldKind.Node,
    };

    /// <summary>The value in its saved form.</summary>
    /// <exception cref="ArgumentException">It does not fit the type.</exception>
    internal static JsonNode? Check(string name, BlackboardType type, JsonNode? value)
    {
        if (value is null) return null;
        try { return ScriptValue.Write(KindOf(type), ScriptValue.Read(KindOf(type), value)); }
        catch (ArgumentException error) { throw new ArgumentException($"The blackboard value '{name}': {error.Message}."); }
    }
}

/// <summary>
/// The typed values that the states, tasks and conditions of a running graph share with the scripts:
/// <c>runner.Blackboard.Set("alarm", true)</c>. A value is empty until something sets it, and then reads as the default of its type.
/// </summary>
public sealed class Blackboard
{
    private struct Slot
    {
        public string Name;
        public BlackboardType Type;
        public bool Set;
        public int Whole;
        public Vector3 Vector;
        public object? Reference;
        public JsonNode? Default;
    }

    private readonly Node _owner;
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private Slot[] _slots = [];
    private int _count;

    internal Blackboard(Node owner) => _owner = owner;

    /// <summary>The names of the values, in the order the graph declares them.</summary>
    public IReadOnlyList<string> Names => [.. _slots.Take(_count).Select(slot => slot.Name)];

    /// <summary>Grows with every value that changes.</summary>
    public int Version { get; private set; }

    /// <summary>A value changed; the argument is its name.</summary>
    public event Action<string>? Changed;

    public bool Has(string name) => _index.ContainsKey(name);

    /// <summary>The type of a value, or null when the graph has none of this name.</summary>
    public BlackboardType? TypeOf(string name) => _index.TryGetValue(name, out var index) ? _slots[index].Type : null;

    /// <summary>Whether something set the value. A node that left the scene counts as not set.</summary>
    /// <exception cref="ArgumentException">The graph has no such value.</exception>
    public bool IsSet(string name)
    {
        ref var slot = ref Find(name);
        return slot.Set && (slot.Type != BlackboardType.Node || slot.Reference is Node node && InScene(node));
    }

    /// <summary>
    /// The value as bool, int, float, string, Vector3 or <see cref="Node"/>. An int also reads as a float. An empty value reads as the default of its type.
    /// </summary>
    /// <exception cref="ArgumentException">The graph has no such value, or it holds another type.</exception>
    public T Get<T>(string name)
    {
        ref var slot = ref Find(name);
        if (typeof(T) == typeof(bool) && slot.Type == BlackboardType.Bool)
        {
            var on = slot.Whole != 0;
            return Unsafe.As<bool, T>(ref on);
        }
        if (typeof(T) == typeof(int) && slot.Type == BlackboardType.Int) return Unsafe.As<int, T>(ref slot.Whole);
        if (typeof(T) == typeof(float) && slot.Type is BlackboardType.Float or BlackboardType.Int)
        {
            var number = slot.Type == BlackboardType.Int ? slot.Whole : slot.Vector.X;
            return Unsafe.As<float, T>(ref number);
        }
        if (typeof(T) == typeof(Vector3) && slot.Type == BlackboardType.Vector) return Unsafe.As<Vector3, T>(ref slot.Vector);
        if (typeof(T) == typeof(string) && slot.Type == BlackboardType.Text) return (T)(slot.Reference ?? "");
        if (typeof(T) == typeof(Node) && slot.Type == BlackboardType.Node) return (T)slot.Reference!;
        throw Mismatch(name, slot.Type, typeof(T));
    }

    /// <summary>Changes the value, of the types <see cref="Get{T}"/> knows. A null text or node empties it.</summary>
    /// <exception cref="ArgumentException">The graph has no such value, it holds another type, or a number is not finite.</exception>
    public void Set<T>(string name, T value)
    {
        ref var slot = ref Find(name);
        if (typeof(T) == typeof(bool) && slot.Type == BlackboardType.Bool) Store(ref slot, Unsafe.As<T, bool>(ref value) ? 1 : 0, default, null, true);
        else if (typeof(T) == typeof(int) && slot.Type == BlackboardType.Int) Store(ref slot, Unsafe.As<T, int>(ref value), default, null, true);
        else if (typeof(T) == typeof(int) && slot.Type == BlackboardType.Float) Store(ref slot, 0, new(Unsafe.As<T, int>(ref value), 0, 0), null, true);
        else if (typeof(T) == typeof(float) && slot.Type == BlackboardType.Float) Store(ref slot, 0, Finite(new(Unsafe.As<T, float>(ref value), 0, 0)), null, true);
        else if (typeof(T) == typeof(Vector3) && slot.Type == BlackboardType.Vector) Store(ref slot, 0, Finite(Unsafe.As<T, Vector3>(ref value)), null, true);
        else if (typeof(T) == typeof(string) && slot.Type == BlackboardType.Text || typeof(T) == typeof(Node) && slot.Type == BlackboardType.Node)
            Store(ref slot, 0, default, value, value is not null);
        else throw Mismatch(name, slot.Type, typeof(T));

        static Vector3 Finite(Vector3 vector) =>
            float.IsFinite(vector.LengthSquared()) ? vector : throw new ArgumentException("A blackboard value needs finite numbers.", nameof(value));
    }

    /// <summary>Empties the value.</summary>
    /// <exception cref="ArgumentException">The graph has no such value.</exception>
    public void Clear(string name) => Store(ref Find(name), 0, default, null, false);

    /// <summary>The point a Vector holds, or where the node of a Node value stands. False when the value is empty or of another type.</summary>
    /// <exception cref="ArgumentException">The graph has no such value.</exception>
    public bool TryGetPosition(string name, out Vector3 position)
    {
        ref var slot = ref Find(name);
        position = slot.Type == BlackboardType.Vector ? slot.Vector : default;
        if (slot.Type == BlackboardType.Vector) return slot.Set;
        if (slot.Reference is not Node node || !InScene(node)) return false;
        position = node.WorldMatrix.Translation;
        return true;
    }

    /// <summary>Gives <paramref name="to"/> what <paramref name="from"/> holds.</summary>
    /// <exception cref="ArgumentException">The graph lacks one of them, or their types differ.</exception>
    internal void Copy(string from, string to)
    {
        ref var source = ref Find(from);
        ref var target = ref Find(to);
        if (source.Type != target.Type) throw new ArgumentException($"The blackboard value '{to}' is a {target.Type}, and '{from}' is a {source.Type}.");
        Store(ref target, source.Whole, source.Vector, source.Reference, source.Set);
    }

    /// <summary>Declares a value unless one of this name and type is there already.</summary>
    internal void Declare(BlackboardEntry entry)
    {
        if (_index.TryGetValue(entry.Name, out var index))
        {
            if (_slots[index].Type != entry.Type)
                throw new ArgumentException($"The graphs that share a blackboard declare '{entry.Name}' as {_slots[index].Type} and as {entry.Type}.");
            return;
        }
        if (_count == _slots.Length) Array.Resize(ref _slots, Math.Max(4, _count * 2));
        _slots[_count] = new() { Name = entry.Name, Type = entry.Type, Default = entry.Default };
        _index.Add(entry.Name, _count++);
        if (entry.Default is not null) Write(entry.Name, entry.Default);
    }

    /// <summary>The values, and of a node only whether there is one: a spawned node has another Id in each run.</summary>
    internal void AddTo(SessionSum sum)
    {
        for (var index = 0; index < _count; index++)
        {
            ref var slot = ref _slots[index];
            sum.Add((ulong)(uint)slot.Whole << 1 | (slot.Set ? 1u : 0u));
            sum.Add(slot.Vector);
            if (slot.Reference is string text) sum.Add(text);
        }
    }

    /// <summary>Puts back what the graph starts with.</summary>
    internal void Reset()
    {
        for (var index = 0; index < _count; index++) Write(_slots[index].Name, _slots[index].Default);
    }

    /// <summary>The value in the form of script fields; null when it is empty.</summary>
    internal JsonNode? Read(string name)
    {
        ref var slot = ref Find(name);
        return !slot.Set ? null : slot.Type switch
        {
            BlackboardType.Bool => slot.Whole != 0,
            BlackboardType.Int => slot.Whole,
            BlackboardType.Float => slot.Vector.X,
            BlackboardType.Text => (string?)slot.Reference,
            BlackboardType.Vector => ScriptValue.Write(ScriptFieldKind.Vector3, slot.Vector),
            _ => ScriptValue.Write(ScriptFieldKind.Node, slot.Reference!),
        };
    }

    /// <exception cref="ArgumentException">There is no such value, it does not fit, or its node is not in the scene.</exception>
    internal void Write(string name, JsonNode? value)
    {
        ref var slot = ref Find(name);
        if (value is null)
        {
            Clear(name);
            return;
        }
        switch (ScriptValue.Read(BlackboardEntry.KindOf(slot.Type), value))
        {
            case bool on: Store(ref slot, on ? 1 : 0, default, null, true); break;
            case int whole: Store(ref slot, whole, default, null, true); break;
            case float number: Store(ref slot, 0, new(number, 0, 0), null, true); break;
            case Vector3 vector: Store(ref slot, 0, vector, null, true); break;
            case string text: Store(ref slot, 0, default, text, true); break;
            case Guid id:
                Store(ref slot, 0, default, Scene.AuthoredNodes(Root(_owner)).FirstOrDefault(node => node.Id == id)
                    ?? throw new ArgumentException($"the scene has no node '{id}'"), true);
                break;
        }
    }

    private void Store(ref Slot slot, int whole, Vector3 vector, object? reference, bool set)
    {
        if (slot.Set == set && slot.Whole == whole && slot.Vector == vector && Equals(slot.Reference, reference)) return;
        (slot.Whole, slot.Vector, slot.Reference, slot.Set) = (whole, vector, reference, set);
        Version++;
        Changed?.Invoke(slot.Name);
    }

    private ref Slot Find(string name)
    {
        if (!_index.TryGetValue(name, out var index)) throw new ArgumentException($"The blackboard has no value '{name}'.", nameof(name));
        return ref _slots[index];
    }

    private bool InScene(Node node) => Root(node) == Root(_owner);

    private static Node Root(Node node)
    {
        while (node.Parent is { } parent) node = parent;
        return node;
    }

    private static ArgumentException Mismatch(string name, BlackboardType type, Type asked) =>
        new($"The blackboard value '{name}' is a {type}, not a {asked.Name}.");
}
