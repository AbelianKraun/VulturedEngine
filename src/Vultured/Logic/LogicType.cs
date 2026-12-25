#if !VULTURED_BROWSER
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Vultured.Logic;

/// <summary>What the editor knows of a task or condition class. It holds no reflection objects, so it outlives the script assembly it came from.</summary>
internal sealed record LogicType(string Type, string Label, string Category, string Description, bool IsCondition, ScriptField[] Fields)
{
    /// <summary>The classes that come with the engine.</summary>
    public static LogicType[] BuiltIn { get; } = [.. LogicTypes.BuiltIn.Values.Select(create => Describe(create().GetType()))];

    public static LogicType Describe([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type type)
    {
        var fields = ScriptField.Describe(type, out var problem);
        if (problem is not null) Log.Warning($"{type.FullName}: the editor cannot show the default values of its fields because its constructor failed. {problem}");
        var about = type.GetCustomAttribute<LogicNodeAttribute>();
        return new(type.FullName!, about?.Name ?? type.Name, about?.Category ?? "Project", about?.Description ?? "",
            typeof(LogicCondition).IsAssignableFrom(type), fields);
    }
}
#endif
